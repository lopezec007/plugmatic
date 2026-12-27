using System.Diagnostics;

namespace Plugmatic.Cli.Services;

/// <summary>Where the user stands with the group that owns the serial ports (Linux).</summary>
public enum DialoutState
{
    /// <summary>This process holds the group: serial ports will open.</summary>
    Active,
    /// <summary>
    /// The group database lists the user, but this process does not hold the group. Groups
    /// are fixed when a process starts and inherited from there, so the membership was
    /// added after whatever launched this terminal.
    /// </summary>
    AddedButNotInThisSession,
    /// <summary>The user is not in the group at all.</summary>
    NotMember,
}

/// <summary>
/// The 'dialout' check and its fix-it text, shared by doctor and the port-open error so
/// the two cannot disagree. The distinction that matters is between "not a member" and
/// "a member, but not here yet": the second is not cured by running usermod again, and
/// on a systemd desktop is often not cured by logging out either — the per-user service
/// manager can outlive the logout, and terminals it launches inherit its stale groups.
/// </summary>
public static class SerialAccess
{
    public const string Group = "dialout";

    public static DialoutState Probe()
    {
        // `id -nG` reports the calling process's groups; `id -nG <user>` reads the group
        // database instead. The gap between the two is the state we are looking for.
        if (IdGroups(null).Contains(Group)) return DialoutState.Active;
        return IdGroups(Environment.UserName).Contains(Group)
            ? DialoutState.AddedButNotInThisSession
            : DialoutState.NotMember;
    }

    /// <summary>Fix-it lines for a state; empty when access is fine.</summary>
    public static IReadOnlyList<string> Hint(DialoutState state) => state switch
    {
        DialoutState.NotMember =>
        [
            $"Run: sudo usermod -aG {Group} $USER   then log out and back in.",
            "If this check still fails after that, run doctor again: it will say why.",
        ],
        DialoutState.AddedButNotInThisSession =>
        [
            $"You are in '{Group}', but this terminal started without it: group membership is",
            "fixed when a session starts, and your desktop's session predates the change.",
            "Logging out may not replace it (the systemd user manager can survive a logout).",
            "  Reboot to fix it everywhere, or",
            $"  run 'newgrp {Group}' to get a shell that has it now.",
        ],
        _ => [],
    };

    private static string[] IdGroups(string? user)
    {
        try
        {
            var psi = new ProcessStartInfo("id") { RedirectStandardOutput = true, RedirectStandardError = true };
            psi.ArgumentList.Add("-nG");
            if (user is not null) psi.ArgumentList.Add(user);
            using var p = Process.Start(psi)!;
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            return output.Split([' ', '\n'], StringSplitOptions.RemoveEmptyEntries);
        }
        catch
        {
            return [];
        }
    }
}
