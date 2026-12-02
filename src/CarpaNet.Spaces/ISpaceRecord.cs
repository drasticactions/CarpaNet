namespace CarpaNet.Spaces;

/// <summary>
/// A record type of a collection that space type <typeparamref name="TSpace"/> declares. The source generator adds
/// this interface to the record types a space def lists.
/// </summary>
public interface ISpaceRecord<TSpace>
    where TSpace : ISpaceType
{
    /// <summary>
    /// Gets the collection NSID of the record type.
    /// </summary>
    static abstract string Collection { get; }
}
