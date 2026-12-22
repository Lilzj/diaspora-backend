using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Diaspora.Analyzers;

/// <summary>
/// Reads one method: what it changes, and where the things it changes and returns came from.
/// <para>
/// <b>It follows names, not paths.</b> A local assigned twice may hold either value, whichever line
/// is asked about. That is coarser than what the compiler knows, and it errs on the quiet side: a
/// handler that checks an untracked row and then loads the same one tracked holds both, and
/// <see cref="UntrackedChangeAnalyzer"/> reports only what can have come from nowhere but an
/// untracked read.
/// </para>
/// </summary>
internal sealed class RowReader
{
    /// <summary>The methods that change a collection. <c>Contains</c> and <c>Count</c> do not.</summary>
    private static readonly HashSet<string> CollectionWrites = new(StringComparer.Ordinal)
    {
        "Add", "AddRange", "Clear", "Enqueue", "ExceptWith", "Insert", "InsertRange", "IntersectWith", "Push",
        "Remove", "RemoveAll", "RemoveAt", "RemoveRange", "RemoveWhere", "TryAdd", "UnionWith"
    };

    private readonly IMethodSymbol _method;

    /// <summary>What each local and lambda parameter may hold. A null is a value that cannot be followed.</summary>
    private readonly Dictionary<ISymbol, List<IOperation?>> _held = new(SymbolEqualityComparer.Default);

    private RowReader(IMethodSymbol method) => _method = method;

    public static RowFacts Read(IMethodSymbol method, ImmutableArray<IOperation> body)
    {
        var reader = new RowReader(method);
        var operations = body.SelectMany(block => block.DescendantsAndSelf()).ToList();

        foreach (var operation in operations)
        {
            reader.Remember(operation);
        }

        return new RowFacts(
            reader.Returned(operations),
            [.. operations.SelectMany(reader.ChangesIn).Where(change => !change.To.IsEmpty)]);
    }

    private ImmutableArray<Origin> Returned(List<IOperation> operations)
    {
        var search = new Search();

        foreach (var value in ReturnedFrom(null, operations))
        {
            if (HoldsRows(value.Type))
            {
                Trace(value, search);
            }
            else
            {
                search.Add(Origin.Elsewhere);
            }
        }

        return search.Found;
    }

    /// <summary>What a function returns, leaving out what the lambdas inside it return.</summary>
    private static IEnumerable<IOperation> ReturnedFrom(IOperation? function, IEnumerable<IOperation> body)
    {
        foreach (var returned in body.OfType<IReturnOperation>())
        {
            if (returned.ReturnedValue is { } value && FunctionAround(returned) == function)
            {
                yield return value;
            }
        }
    }

    private static IOperation? FunctionAround(IOperation operation)
    {
        var around = operation.Parent;

        while (around is not (null or IAnonymousFunctionOperation or ILocalFunctionOperation))
        {
            around = around.Parent;
        }

        return around;
    }

    // ── What each name holds ─────────────────────────────────────────────

    private void Remember(IOperation operation)
    {
        switch (operation)
        {
            case IVariableDeclaratorOperation { Initializer.Value: { } value } declared:
                Hold(declared.Symbol, value);
                break;

            case IAssignmentOperation { Target: ILocalReferenceOperation name } assigned:
                Hold(name.Local, assigned.Value);
                break;

            case IDeconstructionAssignmentOperation assigned:
                foreach (var name in assigned.Target.DescendantsAndSelf().OfType<ILocalReferenceOperation>())
                {
                    Hold(name.Local, assigned.Value);
                }

                break;

            case IForEachLoopOperation loop:
                foreach (var name in loop.Locals)
                {
                    Hold(name, loop.Collection);
                }

                break;

            case IDeclarationPatternOperation { DeclaredSymbol: { } name }:
                Hold(name, Matched(operation));
                break;

            case IRecursivePatternOperation { DeclaredSymbol: { } name }:
                Hold(name, Matched(operation));
                break;

            case IInvocationOperation call:
                foreach (var argument in call.Arguments)
                {
                    RememberFilledIn(call, argument);
                }

                break;
        }
    }

    /// <summary>
    /// The names a call fills in: a lambda's parameters, and the variable an <c>out</c> argument
    /// declares. <c>rows.ForEach(row => …)</c> hands the lambda one of the rows, and
    /// <c>rows.TryGetValue(id, out var row)</c> hands one back.
    /// </summary>
    private void RememberFilledIn(IInvocationOperation call, IArgumentOperation argument)
    {
        if (Unwrap(argument.Value) is IAnonymousFunctionOperation lambda)
        {
            foreach (var parameter in lambda.Symbol.Parameters)
            {
                Fill(parameter, parameter.Type);
            }
        }
        else if (argument.Parameter?.RefKind is RefKind.Out or RefKind.Ref)
        {
            foreach (var name in argument.Value.DescendantsAndSelf().OfType<ILocalReferenceOperation>())
            {
                Fill(name.Local, name.Type);
            }
        }

        void Fill(ISymbol name, ITypeSymbol? type)
        {
            var given = Given(call, type)
                .Where(value => value != argument.Value && !IsFunction(value.Type))
                .ToList();

            foreach (var value in given)
            {
                Hold(name, value);
            }

            if (given.Count == 0)
            {
                Hold(name, null);
            }
        }
    }

    private void Hold(ISymbol name, IOperation? value)
    {
        if (!_held.TryGetValue(name, out var values))
        {
            _held[name] = values = [];
        }

        values.Add(value);
    }

    /// <summary>What a pattern was matched against: <c>row is { } found</c>, or a <c>switch</c>.</summary>
    private static IOperation? Matched(IOperation pattern)
    {
        for (var around = pattern.Parent; around is not null; around = around.Parent)
        {
            switch (around)
            {
                case IIsPatternOperation match:
                    return match.Value;
                case ISwitchExpressionOperation choice:
                    return choice.Value;
                case ISwitchOperation choice:
                    return choice.Value;
            }
        }

        return null;
    }

    // ── What is done to a row ────────────────────────────────────────────

    private IEnumerable<Change> ChangesIn(IOperation operation)
    {
        switch (operation)
        {
            case IInvocationOperation call:
                return ChangesBy(call);
            case IAssignmentOperation assigned:
                return ChangesTo(assigned.Target);
            case IIncrementOrDecrementOperation stepped:
                return ChangesTo(stepped.Target);
            default:
                return [];
        }
    }

    private IEnumerable<Change> ChangesBy(IInvocationOperation call)
    {
        var method = call.TargetMethod.OriginalDefinition;

        if (IsOurs(method))
        {
            // Whether it changes any of them is for its own body to say, once every method is read.
            foreach (var (value, number) in Inputs(call))
            {
                if (HoldsRows(value.Type))
                {
                    yield return new Change(OriginsOf(value), method.Name, method, number);
                }
            }
        }
        else if (method.ReturnsVoid && call.Instance is { } row && IsRow(row.Type))
        {
            // `RaiseDomainEvent(…)`, inherited from the platform. It returns nothing, so it is called
            // for what it does.
            yield return new Change(OriginsOf(row), method.Name);
        }
        else if (WritesToCollection(method) && call.Instance is IMemberReferenceOperation collection &&
                 RowAround(collection) is { } owner)
        {
            yield return new Change(OriginsOf(owner), method.Name);
        }
    }

    private IEnumerable<Change> ChangesTo(IOperation target)
    {
        if (target is ITupleOperation tuple)
        {
            return tuple.Elements.SelectMany(ChangesTo);
        }

        return target is IMemberReferenceOperation member && RowAround(member) is { } row
            ? [new Change(OriginsOf(row), member.Member.Name)]
            : [];
    }

    /// <summary>
    /// By name and by what comes back, because <c>row.ExpiresAt.Add(grace)</c> is an <c>Add</c> too
    /// and changes nothing.
    /// </summary>
    private static bool WritesToCollection(IMethodSymbol method) =>
        CollectionWrites.Contains(method.Name) &&
        method.ReturnType.SpecialType is
            SpecialType.System_Void or SpecialType.System_Boolean or SpecialType.System_Int32;

    /// <summary>The row a member belongs to: <c>row.Name</c>, <c>row.Tags[0]</c> and <c>_tags</c>.</summary>
    private IOperation? RowAround(IMemberReferenceOperation member)
    {
        var owner = member.Instance;

        while (owner is IMemberReferenceOperation outer && !IsRow(owner.Type))
        {
            owner = outer.Instance;
        }

        // `new Row { Name = … }` fills in an object that nobody has read.
        var isBeingMade = owner is IInstanceReferenceOperation
        {
            ReferenceKind: InstanceReferenceKind.ImplicitReceiver
        };

        return IsRow(owner?.Type) && !isBeingMade ? owner : null;
    }

    // ── Where a value came from ──────────────────────────────────────────

    private ImmutableArray<Origin> OriginsOf(IOperation value, Search? around = null)
    {
        var search = new Search(around);
        Trace(value, search);

        return search.Found;
    }

    private void Trace(IOperation? value, Search search)
    {
        switch (value)
        {
            case null:
            case { ConstantValue.HasValue: true }:
            case IDefaultValueOperation:
            case IThrowOperation:
                break;

            case IAwaitOperation awaited:
                Trace(awaited.Operation, search);
                break;

            case ITranslatedQueryOperation query:
                Trace(query.Operation, search);
                break;

            case ISpreadOperation spread:
                Trace(spread.Operand, search);
                break;

            case IConversionOperation or IDelegateCreationOperation:
                Trace(Unwrap(value), search);
                break;

            case ICoalesceOperation either:
                Trace(either.Value, search);
                Trace(either.WhenNull, search);
                break;

            case IConditionalOperation either:
                Trace(either.WhenTrue, search);
                Trace(either.WhenFalse, search);
                break;

            case ISwitchExpressionOperation choice:
                TraceAll(choice.Arms.Select(arm => arm.Value), search);
                break;

            case IConditionalAccessOperation access:
                Trace(access.WhenNotNull, search);
                break;

            case IConditionalAccessInstanceOperation:
                Trace(Accessed(value), search);
                break;

            case ILocalReferenceOperation { Local: { } name }:
                TraceName(name, search);
                break;

            case IParameterReferenceOperation { Parameter: { } name }:
                if (SymbolEqualityComparer.Default.Equals(name.ContainingSymbol, _method))
                {
                    search.Add(new Origin(name.Ordinal + 1));
                }
                else
                {
                    TraceName(name, search);
                }

                break;

            case IInstanceReferenceOperation:
                search.Add(new Origin(input: 0));
                break;

            // A query kept behind a property, which some repositories do with `AsNoTracking` in it.
            case IPropertyReferenceOperation { Instance: { } holder, Property: { GetMethod: { } getter } property }
                when IsOurs(property) && IsQuery(property.Type) && !property.IsIndexer:
                search.Add(new Origin(value, getter.OriginalDefinition, [OriginsOf(holder, search)]));
                break;

            // Read off whatever holds it: a Result's Value, a page's Items, a row's own children.
            case IMemberReferenceOperation { Instance: { } holder } and not IMethodReferenceOperation:
                Trace(holder, search);
                break;

            case IArrayElementReferenceOperation element:
                Trace(element.ArrayReference, search);
                break;

            case IInvocationOperation call:
                TraceCall(call, search);
                break;

            // What LINQ is told to make of each row.
            case IAnonymousFunctionOperation lambda:
                TraceAll(ReturnedFrom(lambda, lambda.Body.Descendants()), search);
                break;

            // A new row has come from nowhere, whatever it was made from.
            case IObjectCreationOperation when IsRow(value.Type):
                break;

            // A new list or page holds what it was given, and so does a tuple.
            case IObjectCreationOperation made when !IsOurs(made.Type):
                TraceAll(made.Arguments.Select(argument => argument.Value).Where(HoldsRows), search);
                break;

            case ITupleOperation made:
                TraceAll(made.Elements.Where(HoldsRows), search);
                break;

            case IArrayCreationOperation { Initializer: { } items }:
                TraceAll(items.ElementValues, search);
                break;

            case ICollectionExpressionOperation items:
                TraceAll(items.Elements, search);
                break;

            default:
                search.Add(Origin.Elsewhere);
                break;
        }
    }

    private void TraceAll(IEnumerable<IOperation> values, Search search)
    {
        foreach (var value in values)
        {
            Trace(value, search);
        }
    }

    private void TraceName(ISymbol name, Search search)
    {
        if (!_held.TryGetValue(name, out var values))
        {
            search.Add(Origin.Elsewhere);
        }
        else if (search.Asks(name))
        {
            foreach (var value in values)
            {
                if (value is null)
                {
                    search.Add(Origin.Elsewhere);
                }

                Trace(value, search);
            }
        }
    }

    private void TraceCall(IInvocationOperation call, Search search)
    {
        var method = call.TargetMethod.OriginalDefinition;

        if (method.Name is "AsNoTracking" or "AsNoTrackingWithIdentityResolution")
        {
            search.Add(new Origin(call, method));
        }
        else if (method.Name is "AsTracking")
        {
            search.Add(Origin.Elsewhere);
        }
        else if (IsOurs(method))
        {
            var inputs = new ImmutableArray<Origin>[method.Parameters.Length + 1];

            // A repository is no row, and whatever it keeps in a field may have come from anywhere.
            for (var number = 0; number < inputs.Length; number++)
            {
                inputs[number] = [Origin.Elsewhere];
            }

            foreach (var (value, number) in Inputs(call))
            {
                if (HoldsRows(value.Type))
                {
                    inputs[number] = OriginsOf(value, search);
                }
            }

            search.Add(new Origin(call, method, [.. inputs]));
        }
        else
        {
            // LINQ, Entity Framework and the Result helpers have no rows of their own. What comes out
            // is what a lambda was told to make, or else whatever went in of the same type.
            var given = Given(call, call.Type).ToList();
            var makers = given.Where(value => IsFunction(value.Type)).ToList();

            TraceAll(makers.Count > 0 ? makers : given, search);

            // An object may have rows of its own: a context, or a dictionary the lambda is to fill.
            if (!method.IsStatic && (given.Count == 0 || makers.Count > 0))
            {
                search.Add(Origin.Elsewhere);
            }
        }
    }

    /// <summary>
    /// What went into a call that can lead to rows of this type. Nothing, for a method of this
    /// assembly: what that one does with its inputs is in its own body.
    /// </summary>
    private IEnumerable<IOperation> Given(IInvocationOperation call, ITypeSymbol? wanted) =>
        IsOurs(call.TargetMethod)
            ? []
            : Inputs(call).Select(input => input.Value).Where(value => Shares(value.Type, wanted));

    /// <summary>What a call is given, numbered as <see cref="Origin.Input"/> is.</summary>
    private static IEnumerable<(IOperation Value, int Number)> Inputs(IInvocationOperation call)
    {
        if (call.Instance is { } instance)
        {
            yield return (instance, 0);
        }

        foreach (var argument in call.Arguments)
        {
            if (argument.Parameter is { } parameter)
            {
                yield return (argument.Value, parameter.Ordinal + 1);
            }
        }
    }

    private static IOperation Unwrap(IOperation operation) => operation switch
    {
        IConversionOperation conversion => Unwrap(conversion.Operand),
        IDelegateCreationOperation creation => Unwrap(creation.Target),
        _ => operation
    };

    /// <summary>What a <c>?.</c> was asked of.</summary>
    private static IOperation? Accessed(IOperation placeholder)
    {
        var inside = placeholder;

        for (var around = placeholder.Parent; around is not null; inside = around, around = around.Parent)
        {
            if (around is IConditionalAccessOperation access && access.WhenNotNull == inside)
            {
                return access.Operation;
            }
        }

        return null;
    }

    // ── What counts as a row ─────────────────────────────────────────────

    /// <summary>
    /// A class of this assembly, whose methods can therefore be read. Records are left out: here they
    /// are ids, requests and answers, and nobody saves one.
    /// </summary>
    private bool IsRow(ITypeSymbol? type) =>
        type is { TypeKind: TypeKind.Class, IsRecord: false, IsAnonymousType: false } && IsOurs(type);

    private bool IsOurs(ISymbol? symbol) =>
        symbol is not null &&
        SymbolEqualityComparer.Default.Equals(symbol.ContainingAssembly, _method.ContainingAssembly);

    private static bool IsFunction(ITypeSymbol? type) =>
        type is INamedTypeSymbol { DelegateInvokeMethod: not null } or INamedTypeSymbol { Name: "Expression" };

    private static bool IsQuery(ITypeSymbol type) =>
        type.Name is "IQueryable" || type.AllInterfaces.Any(implemented => implemented.Name is "IQueryable");

    private bool HoldsRows(IOperation value) => HoldsRows(value.Type);

    private bool HoldsRows(ITypeSymbol? type) => RowsIn(type).Any();

    private bool Shares(ITypeSymbol? type, ITypeSymbol? other) =>
        RowsIn(type).Any(row => RowsIn(other).Any(candidate =>
            SymbolEqualityComparer.Default.Equals(row, candidate) ||
            PlatformSymbols.DerivesFrom(row, candidate.OriginalDefinition as INamedTypeSymbol) ||
            PlatformSymbols.DerivesFrom(candidate, row.OriginalDefinition as INamedTypeSymbol)));

    /// <summary>The rows a value of this type can lead to: itself, what it holds, or what it returns.</summary>
    private IEnumerable<ITypeSymbol> RowsIn(ITypeSymbol? type) => type switch
    {
        IArrayTypeSymbol array => RowsIn(array.ElementType),
        ITypeParameterSymbol => [type],
        INamedTypeSymbol { DelegateInvokeMethod: { } invoked } => RowsIn(invoked.ReturnType),
        INamedTypeSymbol named => IsRow(named) ? [named] : named.TypeArguments.SelectMany(RowsIn),
        _ => []
    };

    /// <summary>One value being traced: what has been found, and the names already looked into.</summary>
    private sealed class Search(Search? around = null)
    {
        private readonly HashSet<ISymbol> _asked = around is null
            ? new HashSet<ISymbol>(SymbolEqualityComparer.Default)
            : new HashSet<ISymbol>(around._asked, SymbolEqualityComparer.Default);

        private readonly List<Origin> _found = [];

        public ImmutableArray<Origin> Found => [.. _found];

        /// <summary>False the second time. <c>query = query.Where(…)</c> adds nothing to what query was.</summary>
        public bool Asks(ISymbol name) => _asked.Add(name);

        public void Add(Origin origin)
        {
            if (!_found.Any(origin.IsSameAs))
            {
                _found.Add(origin);
            }
        }
    }
}
