namespace Assistant.App.Engine;

/// <summary>How signing in went.</summary>
internal enum SignIn
{
    Done,

    WrongPassword,

    /// <summary>No profile on this PC has this ID.</summary>
    NotOnThisPc,
}

/// <summary>
/// The one person of this copy of the app: a name, an ID and a password. It keeps their words apart from other people's on this
/// PC, and no more than that: the files themselves are open to everybody who can use this Windows account.
/// </summary>
internal interface IProfile
{
    /// <summary>There is a profile.</summary>
    bool Exists { get; }

    string Name { get; }

    string Id { get; }

    /// <summary>The next start doesn't ask for the password.</summary>
    bool StaysSignedIn { get; set; }

    bool IsSignedIn { get; }

    /// <summary>Raised on the thread that changed it.</summary>
    event Action? Changed;

    /// <summary>Makes the profile, and signs in. Null: done; or why not, for the user.</summary>
    Task<string?> CreateAsync(string name, string id, string password, bool stay);

    Task<SignIn> SignInAsync(string id, string password, bool stay);

    void SignOut();

    /// <summary>Another name or ID. Null: done; or why not.</summary>
    string? Rename(string name, string id);

    /// <summary>Another password, for somebody who has just been confirmed. Null: done; or why not.</summary>
    Task<string?> SetPasswordAsync(string password);

    /// <summary>Takes the profile away. What the user has taught the app is not part of it.</summary>
    void Delete();
}

/// <summary>Asks Windows whether the person at the PC is the one who signed in to it: a PIN, face or fingerprint.</summary>
internal interface IWindowsUser
{
    /// <param name="window">The window that Windows' own question belongs to.</param>
    /// <param name="why">For the user, in that question.</param>
    /// <returns>Null: it is them; or why that is not known, for the user.</returns>
    Task<string?> ConfirmAsync(nint window, string why);
}
