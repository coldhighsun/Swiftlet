namespace Swiftlet.Application.Abstractions;

/// <summary>
/// Identifies a draft stored in a server Drafts folder, so a later save can replace it.
/// </summary>
/// <param name="FolderFullName">The full server-side path of the Drafts folder.</param>
/// <param name="UidValidity">The UIDVALIDITY of the folder when the draft was stored.</param>
/// <param name="Uid">The UID of the draft, or 0 when the server did not report it (the draft then cannot be replaced).</param>
/// <param name="LocalId">The identifier of a draft kept in the local store; the server fields are then unused.</param>
public sealed record DraftReference(string FolderFullName, uint UidValidity, uint Uid, Guid? LocalId = null)
{
    /// <summary>
    /// Gets a value indicating whether the draft can be found again to replace or delete it.
    /// </summary>
    public bool CanReplace => LocalId is not null || Uid != 0;

    /// <summary>
    /// Creates the reference of a draft kept in the local store.
    /// </summary>
    /// <param name="id">The identifier of the local draft.</param>
    /// <returns>The reference.</returns>
    public static DraftReference ForLocal(Guid id)
    {
        return new DraftReference(string.Empty, 0, 0, id);
    }
}
