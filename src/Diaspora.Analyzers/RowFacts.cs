using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace Diaspora.Analyzers;

/// <summary>What one method does with rows, as <see cref="RowReader"/> found it.</summary>
internal sealed class RowFacts(ImmutableArray<Origin> returns, ImmutableArray<Change> changes)
{
    /// <summary>Where what it returns came from.</summary>
    public ImmutableArray<Origin> Returns { get; } = returns;

    public ImmutableArray<Change> Changes { get; } = changes;

    /// <summary>
    /// Which of its inputs it changes, numbered as <see cref="Origin.Input"/> is. Empty until every
    /// method has been read, because a method may leave the changing to another.
    /// </summary>
    public HashSet<int> Alters { get; } = [];
}

/// <summary>Something done to a row that changes it, or that hands it to a method which may.</summary>
internal sealed class Change(ImmutableArray<Origin> to, string what, IMethodSymbol? by = null, int input = 0)
{
    /// <summary>Where the row came from. Empty for one that was made on the spot.</summary>
    public ImmutableArray<Origin> To { get; } = to;

    /// <summary>The member that was set or called, for the message.</summary>
    public string What { get; } = what;

    /// <summary>The method it was handed to, whose own body has the answer. Null: a change for certain.</summary>
    public IMethodSymbol? By { get; } = by;

    /// <summary>Which input of that method it was.</summary>
    public int Input { get; } = input;
}

internal enum OriginKind
{
    /// <summary>A query with <c>AsNoTracking</c> in it.</summary>
    Untracked,

    /// <summary>A method of this assembly, whose own body has the answer.</summary>
    Call,

    /// <summary>One of the method's own inputs, so its caller has the answer.</summary>
    Given,

    /// <summary>Anywhere that cannot be followed: a tracked query, a field, another assembly.</summary>
    Elsewhere
}

/// <summary>One place a value may have come from. A value made on the spot has none.</summary>
internal sealed class Origin
{
    public static readonly Origin Elsewhere = new(OriginKind.Elsewhere);

    private Origin(OriginKind kind) => Kind = kind;

    /// <summary>One of the method's own inputs.</summary>
    public Origin(int input)
        : this(OriginKind.Given) => Input = input;

    /// <summary>An untracked query.</summary>
    public Origin(IOperation read, IMethodSymbol method)
        : this(OriginKind.Untracked)
    {
        Read = read.Syntax.GetLocation();
        Method = method;
    }

    /// <summary>A call to a method of this assembly, and where each of its inputs came from.</summary>
    public Origin(IOperation read, IMethodSymbol method, ImmutableArray<ImmutableArray<Origin>> inputs)
        : this(OriginKind.Call)
    {
        Read = read.Syntax.GetLocation();
        Method = method;
        Inputs = inputs;
    }

    public OriginKind Kind { get; }

    /// <summary>The expression that read it, which is what a diagnostic points at.</summary>
    public Location? Read { get; }

    public IMethodSymbol? Method { get; }

    /// <summary>Which input. 0 is the object the method belongs to; its parameters count from 1.</summary>
    public int Input { get; }

    public ImmutableArray<ImmutableArray<Origin>> Inputs { get; } = [];

    public bool IsSameAs(Origin other) =>
        Kind == other.Kind && Input == other.Input && Equals(Read, other.Read);
}
