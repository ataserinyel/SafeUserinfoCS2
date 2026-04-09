using System.Globalization;
using System.Text;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Utils;
using CounterStrikeSharp.API.ValveConstants.Protobuf;
using Microsoft.Extensions.Logging;

namespace SafeUserinfoCS2;

public sealed class SafeUserinfoPlugin : BasePlugin
{
    public override string ModuleName => "Safe Userinfo";
    public override string ModuleVersion => "1.0.0";
    public override string ModuleAuthor => "Ata Serinyel";
    public override string ModuleDescription => "Kicks players with unsafe or malformed UTF-8 names.";

    private string? _logFilePath;

    public override void Load(bool hotReload)
    {
        _logFilePath = Path.Combine(ModuleDirectory, "safeuserinfo_attacks.log");
        Directory.CreateDirectory(ModuleDirectory);
    }

    [GameEventHandler]
    public HookResult OnPlayerConnect(EventPlayerConnect @event, GameEventInfo info)
    {
        if (@event.Bot)
        {
            return HookResult.Continue;
        }

        ValidateFromEvent(@event.Userid, @event.Name, "player_connect");
        return HookResult.Continue;
    }

    [GameEventHandler]
    public HookResult OnPlayerInfo(EventPlayerInfo @event, GameEventInfo info)
    {
        if (@event.Bot)
        {
            return HookResult.Continue;
        }

        ValidateFromEvent(@event.Userid, @event.Name, "player_info");
        return HookResult.Continue;
    }

    [GameEventHandler]
    public HookResult OnPlayerChangeName(EventPlayerChangename @event, GameEventInfo info)
    {
        ValidateFromEvent(@event.Userid, @event.Newname, "player_changename");
        return HookResult.Continue;
    }

    private void ValidateFromEvent(CCSPlayerController? player, string? candidateName, string source)
    {
        if (player is null || !player.IsValid)
        {
            return;
        }

        if (string.IsNullOrEmpty(candidateName))
        {
            KickForInvalidName(player, source, candidateName ?? string.Empty, "empty-name");
            return;
        }

        if (!TryValidateName(candidateName, out var reason))
        {
            KickForInvalidName(player, source, candidateName, reason);
        }
    }

    private bool TryValidateName(string value, out string reason)
    {
        reason = string.Empty;

        if (value.Length > 128)
        {
            reason = "name-too-long";
            return false;
        }

        if (!IsStrictUtf8RoundTrip(value))
        {
            reason = "invalid-utf8-roundtrip";
            return false;
        }

        foreach (var rune in value.EnumerateRunes())
        {
            var codepoint = rune.Value;

            if (IsRejectedCodepoint(codepoint))
            {
                reason = $"rejected-codepoint-U+{codepoint:X4}";
                return false;
            }
        }

        return true;
    }

    private static bool IsStrictUtf8RoundTrip(string value)
    {
        var strictUtf8 = new UTF8Encoding(false, true);

        try
        {
            var bytes = strictUtf8.GetBytes(value);
            var roundTrip = strictUtf8.GetString(bytes);
            return string.Equals(value, roundTrip, StringComparison.Ordinal);
        }
        catch (EncoderFallbackException)
        {
            return false;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    private static bool IsRejectedCodepoint(int codepoint)
    {
        if ((codepoint >= 0x0000 && codepoint <= 0x001F) ||
            (codepoint >= 0x007F && codepoint <= 0x009F))
        {
            return true;
        }

        if (codepoint >= 0x202A && codepoint <= 0x202E)
        {
            return true;
        }

        if (codepoint >= 0x206A && codepoint <= 0x206F)
        {
            return true;
        }

        if (codepoint == 0x2028 || codepoint == 0x2029)
        {
            return true;
        }

        if (codepoint == 0x200B || codepoint == 0x200C || codepoint == 0x200D || codepoint == 0xFEFF)
        {
            return true;
        }

        return false;
    }

    private void KickForInvalidName(CCSPlayerController player, string source, string candidateName, string reason)
    {
        var playerName = Safe(player.PlayerName);
        var steamId = player.AuthorizedSteamID?.SteamId64.ToString(CultureInfo.InvariantCulture) ?? "unknown";
        var ipAddress = player.IpAddress ?? "unknown";
        var escapedCandidate = EscapeForLog(candidateName);

        Logger.LogWarning(
            "Dropping player for invalid name. Name={Name} SteamID={SteamId} IP={Ip} Source={Source} Reason={Reason} Candidate={Candidate}",
            playerName,
            steamId,
            ipAddress,
            source,
            reason,
            escapedCandidate);

        AppendLogLine(
            $"[{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}] Name={playerName} SteamID={steamId} IP={ipAddress} Source={source} Reason={reason} Candidate={escapedCandidate}");

        try
        {
            player.Disconnect(NetworkDisconnectionReason.NETWORK_DISCONNECT_KICKED);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to disconnect player with invalid name.");
        }
    }

    private void AppendLogLine(string message)
    {
        if (string.IsNullOrEmpty(_logFilePath))
        {
            return;
        }

        try
        {
            File.AppendAllText(_logFilePath, message + Environment.NewLine, Encoding.UTF8);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to append Safe Userinfo log file.");
        }
    }

    private static string EscapeForLog(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "<empty>";
        }

        var builder = new StringBuilder(value.Length);
        foreach (var rune in value.EnumerateRunes())
        {
            if (Rune.IsControl(rune) || IsRejectedCodepoint(rune.Value))
            {
                builder.Append(@"\u");
                builder.Append(rune.Value.ToString("X4", CultureInfo.InvariantCulture));
                continue;
            }

            builder.Append(rune.ToString());
        }

        return builder.ToString();
    }

    private static string Safe(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? "unknown" : EscapeForLog(value);
    }
}
