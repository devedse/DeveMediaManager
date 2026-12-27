namespace DeveMediaManager.Data;

/// <summary>An account that can log in to the app.</summary>
public class AppUser
{
    public int Id { get; set; }
    public required string Username { get; set; }
    public required string PasswordHash { get; set; }

    /// <summary>Changes with the password, which ends every session that started before.</summary>
    public required string SecurityStamp { get; set; }
}

/// <summary>A choice someone made in the UI, such as which columns a table shows.</summary>
public class UserPreference
{
    public int UserId { get; set; }
    public required string Key { get; set; }
    public required string Json { get; set; }
}

/// <summary>A configured service, such as one Sonarr server. Credentials are stored encrypted.</summary>
public class ServiceConnection
{
    public int Id { get; set; }

    /// <summary>The key of the service definition, e.g. "sonarr".</summary>
    public required string Type { get; set; }
    public required string Name { get; set; }
    public required string Url { get; set; }
    public string? EncryptedApiKey { get; set; }
    public string? Username { get; set; }
    public string? EncryptedPassword { get; set; }
    public DateTime? CheckedAt { get; set; }
    public bool? CheckSucceeded { get; set; }
    public string? CheckMessage { get; set; }

    /// <summary>Since when it has not answered. Only set after it failed twice in a row, so a restart is not reported as a problem.</summary>
    public DateTime? DownSince { get; set; }

    /// <summary>When everything this service knows was last copied successfully.</summary>
    public DateTime? SyncedAt { get; set; }

    /// <summary>Why the last sync could not copy everything from this service. Null when it could.</summary>
    public string? SyncProblem { get; set; }

    /// <summary>Accept a certificate that nobody vouches for, such as a self-signed one.</summary>
    public bool AcceptAnyCertificate { get; set; }

    /// <summary>For a media server, and for a service that watches one: the id of that server.</summary>
    public string? ServerId { get; set; }

    /// <summary>The server was chosen from the list of the account, so a new address can be looked up when the old one stops working.</summary>
    public bool FollowsServer { get; set; }

    /// <summary>The token belongs to this app's own sign-in, so it can be ended when the service is disconnected.</summary>
    public bool HasOwnSignIn { get; set; }

    /// <summary>
    /// For a media server: the libraries that this app doesn't have to look at, such as one with recordings of games. As
    /// "id of the server:id of the library", because another server has other libraries with the same numbers.
    /// </summary>
    public List<string> LeftOutLibraries { get; set; } = [];
}

/// <summary>Whether a feature is on. Features without a row use the default from their definition.</summary>
public class FeatureSetting
{
    public const int DefaultMinimumPercent = 10;

    public required string Key { get; set; }
    public bool Enabled { get; set; }

    /// <summary>Someone who stopped before this point only had a look, and does not count as having watched it.</summary>
    public int MinimumPercent { get; set; } = DefaultMinimumPercent;

    /// <summary>For the pages that have one switch for everything on them. Titles and torrents have it per rule.</summary>
    public RemovalMode Mode { get; set; }

    public AutoState Auto { get; set; } = new();

    /// <summary>The other settings of the page, see FeatureOptions. Null when nobody changed them.</summary>
    public string? OptionsJson { get; set; }
}

public enum RemovalMode
{
    /// <summary>The app shows what it found, and someone decides.</summary>
    Manual,

    /// <summary>The app removes what it found by itself, one by one.</summary>
    Auto
}

public class AppSetting
{
    public required string Key { get; set; }
    public required string Value { get; set; }
}

/// <summary>What keeps something automatic from removing far more than someone agreed to.</summary>
public class AutoState
{
    /// <summary>How much of the list is left that someone looked at when turning on Auto.</summary>
    public int Confirmed { get; set; }

    /// <summary>Why it stopped by itself. Someone has to look at the list again before it goes on.</summary>
    public string? PausedBecause { get; set; }
    public DateTime? LastRunAt { get; set; }

    /// <summary>What the last run did, or why it did nothing.</summary>
    public string? LastResult { get; set; }

    /// <summary>More than this at once is not what someone agreed to, and may as well be a mistake somewhere.</summary>
    /// <param name="total">How many there are in all, removable or not. In a big library it is normal that a few more go at once.</param>
    public int MostAtOnce(int total) => Confirmed + Math.Clamp(total / 100, 10, 50);

    public void Confirm(int count)
    {
        Confirmed = count;
        PausedBecause = null;
    }

    /// <summary>What is no longer in the list doesn't have to go anymore, so it says nothing about what is normal.</summary>
    public void Lower(int count) => Confirmed = Math.Min(Confirmed, count);
}
