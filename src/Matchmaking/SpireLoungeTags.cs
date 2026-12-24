using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Sts2Matchmaker.Matchmaking;

/// <summary>
/// The Steam lobby data written by another matchmaking mod, Spire Lounge (Workshop 3856956697, MIT,
/// github.com/spire-lounge/spire-lounge - format defined in its src/SpireLounge.Core/LobbyKeys.cs and LobbyCodec.cs),
/// and how to judge one of its rooms from that data alone. Read-only: we never write "sl.*" keys onto a lobby of our
/// own - that format needs a heartbeat, seats, etc. kept up to date, which is Spire Lounge's to do.
///
/// Its rooms are ordinary vanilla Steam lobbies that anyone can join without having Spire Lounge, so they're valid
/// candidates for a fresh match. Kept free of game/Steam types so it can be checked against Spire Lounge's own
/// encoder outside the game; the actual Steam query is SpireLoungeSearchService.
/// </summary>
public static class SpireLoungeTags
{
    /// <summary>Format version - anything other than SupportedProtocol may have changed what the other keys mean.</summary>
    public const string ProtocolKey = "sl.p";
    public const string SupportedProtocol = "1";

    /// <summary>"1" = shown in the public list. "0" = the host only wants people who have the room code.</summary>
    public const string ListedKey = "sl.listed";
    public const string ListedValue = "1";

    /// <summary>PeerVersionInfo.version as is (not lowercased like MatchTags.VersionKey).</summary>
    public const string VersionKey = "sl.gv";

    /// <summary>"lobby" = a new run, "loaded" = a re-opened save only its own players can join.</summary>
    public const string StageKey = "sl.st";
    public const string StageNewRun = "lobby";

    public const string ModHashKey = "sl.mh";
    public const string MaxPlayersKey = "sl.max";
    public const string GameModeKey = "sl.gm";

    /// <summary>Only on custom rooms that are a Blitz or Dread custom run.</summary>
    public const string CustomVariantKey = "sl.gms";

    /// <summary>The level currently set in the room.</summary>
    public const string AscensionKey = "sl.asc";
    public const string HostIdKey = "sl.host";

    /// <summary>"id:language,..." per player, e.g. "7656...:kor".</summary>
    public const string LanguagesKey = "sl.pl";

    /// <summary>"0" = the host turned off random matching (list/code joins only). No key = allowed.</summary>
    public const string RandomMatchKey = "sl.rm";

    /// <summary>Which characters may be picked in this room. No key = no rule.</summary>
    public const string CharacterRuleKey = "sl.rule";

    /// <summary>Marks of the players the host kicked from this room - see KickMark.</summary>
    public const string KickedKey = "sl.kick";

    /// <summary>Unix time, refreshed by the host every 60s. Spire Lounge itself hides rooms older than 180s.</summary>
    public const string HeartbeatKey = "sl.hb";
    public const int HeartbeatStaleSeconds = 180;

    private static string ModeCode(MatchMode mode) => mode switch
    {
        MatchMode.Daily => "daily",
        MatchMode.Custom => "custom",
        MatchMode.Blitz => "blitz",
        MatchMode.Dread => "dread",
        _ => "standard",
    };

    /// <summary>
    /// The value a room we can join has in ModHashKey: FNV-1a over the sorted gameplay mod names (same
    /// "id-version" list as MatchTags.ComputeGameplayModHash) plus the model database hash - i.e. both things the
    /// game's own join handshake compares.
    /// </summary>
    public static string ComputeModHash(IEnumerable<string> gameplayMods, uint idDatabaseHash)
    {
        string text = string.Join("\n", gameplayMods.OrderBy(m => m, StringComparer.Ordinal))
            + "\n#" + idDatabaseHash.ToString("x8", CultureInfo.InvariantCulture);
        uint hash = 2166136261;
        foreach (byte b in Encoding.UTF8.GetBytes(text))
        {
            hash = unchecked((hash ^ b) * 16777619);
        }
        return hash.ToString("x8", CultureInfo.InvariantCulture);
    }

    /// <summary>How a kicked player appears in KickedKey: first 8 hex digits of SHA-256("lobbyId:steamId").</summary>
    public static string KickMark(ulong lobbyId, ulong steamId)
    {
        byte[] hash = SHA256.HashData(Encoding.ASCII.GetBytes(FormattableString.Invariant($"{lobbyId}:{steamId}")));
        return Convert.ToHexString(hash, 0, 4).ToLowerInvariant();
    }

    /// <summary>
    /// Why this room isn't a match, or null if it is. Covers only what Steam's own search filters can't express -
    /// SpireLoungeSearchService already filtered on format version, listed, game version, stage, mods, room size and
    /// free seats.
    /// </summary>
    /// <param name="get">Reads one lobby data key; empty string when the key isn't there.</param>
    /// <param name="language">Normalized language to require of the host, or empty for any.</param>
    /// <param name="ascensionAllowed">Whether a room of this run type at this level fits the player's pick.</param>
    public static string? RejectReason(
        Func<string, string> get, ulong lobbyId, ulong myId, long nowUnix,
        IReadOnlyCollection<MatchMode> gameModes, string language, Func<MatchMode, int, bool> ascensionAllowed)
    {
        if (!long.TryParse(get(HeartbeatKey), NumberStyles.None, CultureInfo.InvariantCulture, out long heartbeat)
            || nowUnix - heartbeat > HeartbeatStaleSeconds)
        {
            return "stale";
        }
        if (get(RandomMatchKey) == "0")
        {
            return "random matching off";
        }
        // Someone matched automatically never saw the rule and has no UI for it here, so leave these rooms to people
        // who picked them on purpose in Spire Lounge.
        if (get(CharacterRuleKey).Length > 0)
        {
            return "character rule";
        }
        if (get(KickedKey).Split(',').Contains(KickMark(lobbyId, myId)))
        {
            return "kicked before";
        }

        string modeCode = get(GameModeKey);
        MatchMode? mode = null;
        foreach (MatchMode candidate in gameModes)
        {
            if (ModeCode(candidate) == modeCode)
            {
                mode = candidate;
                break;
            }
        }
        if (mode == null)
        {
            return $"mode '{modeCode}'";
        }
        // A Blitz/Dread custom run counts ascension on that mode's own scale, not the one picked for custom rooms.
        if (get(CustomVariantKey).Length > 0)
        {
            return "custom variant";
        }
        // Daily's level is fixed by the date and Dread's is always A10, so there's nothing to match on for either.
        if (mode is not (MatchMode.Daily or MatchMode.Dread)
            && (!int.TryParse(get(AscensionKey), NumberStyles.None, CultureInfo.InvariantCulture, out int ascension)
                || !ascensionAllowed(mode.Value, ascension)))
        {
            return $"ascension '{get(AscensionKey)}'";
        }

        if (language.Length > 0 && HostLanguage(get(LanguagesKey), get(HostIdKey)) != language)
        {
            return "language";
        }
        return null;
    }

    private static string HostLanguage(string languages, string hostId)
    {
        foreach (string entry in languages.Split(','))
        {
            string[] parts = entry.Split(':');
            if (parts.Length == 2 && parts[0] == hostId)
            {
                return parts[1];
            }
        }
        return string.Empty;
    }
}
