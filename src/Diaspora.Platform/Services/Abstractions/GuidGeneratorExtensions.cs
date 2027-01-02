namespace Diaspora.Platform.Services.Abstractions;

/// <summary>Several ids at once.</summary>
public static class GuidGeneratorExtensions
{
    /// <summary>
    /// As many new ids as asked for, the lowest first.
    /// <para>
    /// <b>One id after another is not enough.</b> They grow from one millisecond to the next, and two of the same
    /// millisecond come in any order. A save writes the rows of a table in the order of their ids, so two requests that
    /// write the same rows could do it in opposite orders. Then each waits for the other, until the database ends one of
    /// them.
    /// </para>
    /// </summary>
    public static Guid[] NewSequentialGuids(this IGuidGenerator guids, int count)
    {
        ArgumentNullException.ThrowIfNull(guids);

        var made = new Guid[count];

        for (var index = 0; index < count; index++)
        {
            made[index] = guids.NewSequentialGuid();
        }

        Array.Sort(made);

        return made;
    }
}
