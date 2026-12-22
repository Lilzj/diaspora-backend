using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Diaspora.Analyzers;

/// <summary>
/// A change to a row Entity Framework is not tracking, which is a change nobody will ever see.
/// <para>
/// <b>Five of these shipped and no test caught one.</b> Nobody could leave an organisation, no
/// attendance was ever counted, an edited accommodation type or amenity came back unedited, and
/// every service category said it held no businesses. Each looks right where it is written: the row
/// is loaded, changed and saved. What is wrong is <c>AsNoTracking</c>, two files away behind an
/// interface, and the answer that says it worked is rendered from the changed copy.
/// </para>
/// <para>
/// <b>So the question belongs to the whole assembly.</b> Each method is read as the compiler reaches
/// it (<see cref="RowReader"/>), and at compilation end the methods are put together: which of them
/// change what they are given, and which rows came from an untracked read.
/// </para>
/// <para>
/// <b>It reports only what it is sure of.</b> A row that may also have been read with tracking, or
/// that came from somewhere it cannot follow, is left alone. This rule stops a Release build, so it
/// would rather miss a case than be wrong about one.
/// </para>
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class UntrackedChangeAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        [Rules.UntrackedRowChanged];

    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);

        context.RegisterCompilationStartAction(OnCompilationStart);
    }

    private static void OnCompilationStart(CompilationStartAnalysisContext context)
    {
        // Where Entity Framework is not in scope there is no tracking to be without.
        if (context.Compilation.GetTypeByMetadataName(
                "Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions") is null)
        {
            return;
        }

        var symbols = PlatformSymbols.For(context.Compilation);
        var methods = new ConcurrentDictionary<IMethodSymbol, RowFacts>(SymbolEqualityComparer.Default);

        context.RegisterOperationBlockAction(body =>
        {
            if (body.OwningSymbol is IMethodSymbol method &&
                !PersistenceConventionAnalyzer.IsScaffolded(body.OperationBlocks[0].Syntax.SyntaxTree.FilePath))
            {
                methods[method] = RowReader.Read(method, body.OperationBlocks);
            }
        });

        context.RegisterCompilationEndAction(end => new Verdict(methods, symbols).Report(end));
    }

    /// <summary>Puts the methods together and reports the untracked rows that something changes.</summary>
    private sealed class Verdict
    {
        private readonly ConcurrentDictionary<IMethodSymbol, RowFacts> _methods;
        private readonly PlatformSymbols _symbols;

        /// <summary>The methods that implement or override each one.</summary>
        private readonly ILookup<ISymbol?, IMethodSymbol> _implementations;

        public Verdict(ConcurrentDictionary<IMethodSymbol, RowFacts> methods, PlatformSymbols symbols)
        {
            _methods = methods;
            _symbols = symbols;
            _implementations = Implementations(methods.Keys)
                .ToLookup(pair => pair.Declared, pair => pair.Body, SymbolEqualityComparer.Default);
        }

        public void Report(CompilationAnalysisContext context)
        {
            var changes = _methods
                .SelectMany(entry => entry.Value.Changes.Select(change => (
                    Method: entry.Key,
                    Facts: entry.Value,
                    Change: change,
                    Sources: Sources(change.To).ToList())))
                .ToList();

            // A method that hands its row to one that changes it changes it too, so this is asked
            // again until nothing new turns up.
            bool more;

            do
            {
                more = false;

                foreach (var (_, facts, change, sources) in changes)
                {
                    foreach (var (source, _) in sources)
                    {
                        more |= source.Kind is OriginKind.Given && Changes(change) && facts.Alters.Add(source.Input);
                    }
                }
            }
            while (more);

            var reported = new HashSet<Location>();

            foreach (var (method, _, change, sources) in changes)
            {
                if (sources.All(found => found.Source.Kind is OriginKind.Untracked) &&
                    Changes(change) &&
                    !OnlyAnswers(method.ContainingType))
                {
                    foreach (var (_, read) in sources)
                    {
                        if (reported.Add(read.Read!))
                        {
                            context.ReportDiagnostic(Diagnostic.Create(
                                Rules.UntrackedRowChanged, read.Read, change.What, read.Method!.Name));
                        }
                    }
                }
            }
        }

        private bool Changes(Change change) =>
            change.By is null || Bodies(change.By).Any(body => body.Alters.Contains(change.Input));

        /// <summary>
        /// A query handler saves nothing (DSP4001 sees to that), so a change it makes to its own copy
        /// is for the answer. One that declares a side effect does save, and is not excused.
        /// </summary>
        private bool OnlyAnswers(INamedTypeSymbol type)
        {
            var queries = PlatformSymbols.ImplementedInstancesOf(type, _symbols.QueryHandler);

            return queries.Length > 0 &&
                   !PlatformSymbols.HasAttribute(type, _symbols.SideEffectingAttribute) &&
                   !queries.Any(query =>
                       PlatformSymbols.HasAttribute(query.TypeArguments[0], _symbols.SideEffectingAttribute));
        }

        // ── Following a row back through the methods that returned it ────

        /// <summary>
        /// Where a value was read, and the expression to point at for it: the last one met before the
        /// trail left the method that was asked about.
        /// </summary>
        private IEnumerable<(Origin Source, Origin Read)> Sources(
            ImmutableArray<Origin> origins, Frame? frame = null, Origin? read = null)
        {
            foreach (var origin in origins)
            {
                var from = frame is null ? origin : read!;

                var found = origin.Kind switch
                {
                    OriginKind.Call => Returned(origin, frame, from),
                    OriginKind.Given when frame is not null =>
                        Sources(frame.Call.Inputs[origin.Input], frame.Caller, from),
                    _ => [(origin, from)]
                };

                foreach (var source in found)
                {
                    yield return source;
                }
            }
        }

        private IEnumerable<(Origin Source, Origin Read)> Returned(Origin call, Frame? frame, Origin read)
        {
            // What a method says about itself adds nothing.
            if (frame?.IsInside(call.Method!) is true)
            {
                return [];
            }

            var bodies = Bodies(call.Method!).ToList();

            return bodies.Count == 0
                ? [(Origin.Elsewhere, read)]
                : bodies.SelectMany(body => Sources(body.Returns, new Frame(call, frame), read));
        }

        /// <summary>What a call to this method may run: itself, or whatever implements or overrides it.</summary>
        private IEnumerable<RowFacts> Bodies(IMethodSymbol method)
        {
            if (_methods.TryGetValue(method, out var own))
            {
                yield return own;
            }

            foreach (var body in _implementations[method].SelectMany(Bodies))
            {
                yield return body;
            }
        }

        private static IEnumerable<(IMethodSymbol Declared, IMethodSymbol Body)> Implementations(
            ICollection<IMethodSymbol> methods)
        {
            foreach (var method in methods)
            {
                if (method.OverriddenMethod is { } overridden)
                {
                    yield return (overridden.OriginalDefinition, method);
                }
            }

            foreach (var type in methods.Select(method => method.ContainingType)
                .Where(type => type.TypeKind is TypeKind.Class)
                .Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default))
            {
                foreach (var declared in type.AllInterfaces
                    .SelectMany(contract => contract.GetMembers()).OfType<IMethodSymbol>())
                {
                    // Only a class: an interface method with a body of its own implements itself, and
                    // following that would never end.
                    if (type.FindImplementationForInterfaceMember(declared) is IMethodSymbol
                        {
                            ContainingType.TypeKind: TypeKind.Class
                        } body)
                    {
                        yield return (declared.OriginalDefinition, body.OriginalDefinition);
                    }
                }
            }
        }

        /// <summary>A call being looked into, and the one it was found in.</summary>
        private sealed class Frame(Origin call, Frame? caller)
        {
            public Origin Call { get; } = call;

            public Frame? Caller { get; } = caller;

            public bool IsInside(IMethodSymbol method) =>
                SymbolEqualityComparer.Default.Equals(Call.Method, method) || Caller?.IsInside(method) is true;
        }
    }
}
