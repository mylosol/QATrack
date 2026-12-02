namespace KanbanBoard.Api.Services;

/// <summary>
/// Operator command (1.15.0): <c>dotnet KanbanBoard.Api.dll --hash-password</c>
/// reads the board password from standard input and prints the value for
/// <c>AccessControl:SharedPasswordHash</c>. Used by the Linux admin script, so
/// the password never appears on a command line or in shell history.
/// </summary>
/// <remarks>
/// 1.29.0: the admin password (Settings) must differ from the board password,
/// or anyone who can use the board could change Settings. The script passes the
/// board's hash in <see cref="DifferentFromVariable"/> (an environment variable,
/// so it isn't visible in the process list) and the tool refuses a match.
/// </remarks>
public static class HashPasswordTool
{
    public const string Switch = "--hash-password";

    /// <summary>Environment variable holding a hash the new password must NOT match.</summary>
    public const string DifferentFromVariable = "QATRACK_DIFFERENT_FROM_HASH";

    /// <returns>0 on success, 2 when the password is missing or too short, 3 when it matches <paramref name="mustDifferFrom"/>.</returns>
    public static int Run(TextReader input, TextWriter output, TextWriter error, string? mustDifferFrom = null)
    {
        var password = input.ReadLine()?.TrimEnd('\r');
        if (string.IsNullOrEmpty(password) || password.Length < SharedPasswordHasher.MinimumPasswordLength)
        {
            error.WriteLine($"The password must be at least {SharedPasswordHasher.MinimumPasswordLength} characters.");
            return 2;
        }

        if (!string.IsNullOrWhiteSpace(mustDifferFrom) && SharedPasswordHasher.Verify(password, mustDifferFrom))
        {
            error.WriteLine("Use a different password from the board's: anyone with the board password could otherwise change Settings.");
            return 3;
        }

        output.WriteLine(SharedPasswordHasher.Hash(password));
        return 0;
    }
}
