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
}

/// <summary>Whether a feature is on. Features without a row use the default from their definition.</summary>
public class FeatureSetting
{
    public required string Key { get; set; }
    public bool Enabled { get; set; }
}

public class AppSetting
{
    public required string Key { get; set; }
    public required string Value { get; set; }
}
