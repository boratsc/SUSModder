namespace SUSModder.Core.Data;

/// <summary>Ustawienie zmieniło się od czasu odczytu kopii użytej do zapisu.</summary>
public sealed class UserSettingsConflictException : InvalidOperationException
{
    public UserSettingsConflictException() : base("User settings changed since they were read.") { }
}
