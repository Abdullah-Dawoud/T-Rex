namespace Trex.Core.Platform;

/// <summary>
/// Where account keys are kept, in the words every surface uses, decided by the one store state the Privacy &amp; Security page reports
/// (<see cref="ISecureStore.IsOsProtected"/>). Three surfaces used to promise the operating system's key store unconditionally, including on a
/// computer that has none and keeps the keys in a private file it cannot encrypt, so the product promised protection its own settings page
/// contradicted. One state, one wording, and the second form says plainly which case is true here.
/// </summary>
public static class SecureStoreWording
{
    /// <summary>The full sentence for a page intro.</summary>
    public static string Sentence(bool osProtected) => osProtected
        ? "Account keys are kept in the system's secure key store."
        : "Account keys are kept in T-Rex's private store, and on this computer that store is not encrypted because no system keyring was found.";

    /// <summary>The note beside a key field, where the sentence above would be too long.</summary>
    public static string FieldNote(bool osProtected) => osProtected
        ? "Stored in your system key store; never shown again."
        : "Stored in T-Rex's private store, which is not encrypted on this computer because no system keyring was found; never shown again.";

    /// <summary>The short form for a field label.</summary>
    public static string Label(bool osProtected) => osProtected
        ? " (kept in your system key store)"
        : " (kept in T-Rex's private store, which is not encrypted on this computer)";
}
