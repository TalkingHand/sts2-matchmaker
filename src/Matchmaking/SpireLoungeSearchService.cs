using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Multiplayer.Transport.Steam;
using Sts2Matchmaker.Helpers;
using Steamworks;

namespace Sts2Matchmaker.Matchmaking;

/// <summary>
/// Finds rooms opened with Spire Lounge (see SpireLoungeTags) that fit the same preferences as our own search, so
/// players of either mod aren't split into separate pools. Fresh matches only, and only for a public search: these
/// rooms have no community name, and their re-opened saves don't say who belongs to them.
///
/// The other mod sharing our pool, Online Lobby (Workshop 3855995121), needs nothing here - it writes our own
/// "sts2mm_*" tags on its rooms, so MatchSearchService already finds them.
/// </summary>
public static class SpireLoungeSearchService
{
    /// <summary>Never throws except for cancellation - trouble reading another mod's rooms must not take our own
    /// matching down with it, it just means no candidates from there this time.</summary>
    public static async Task<List<MatchLobbyInfo>> SearchAsync(
        int? maxPlayers,
        string? language,
        ELobbyDistanceFilter region,
        IReadOnlyList<MatchMode> gameModes,
        Func<MatchMode, int> preferredAscensionFor,
        CancellationToken cancelToken)
    {
        var lobbies = new List<MatchLobbyInfo>();
        try
        {
            // Spire Lounge needs a newer game build than the ones without this value, so there's nothing to find.
            if (GameVersionCompat.GetIdDatabaseHash() is not { } idDatabaseHash)
            {
                return lobbies;
            }
            string modHash = SpireLoungeTags.ComputeModHash(ModManager.GetGameplayRelevantModNameList() ?? new List<string>(), idDatabaseHash);

            AddEqualFilter(SpireLoungeTags.ProtocolKey, SpireLoungeTags.SupportedProtocol);
            AddEqualFilter(SpireLoungeTags.ListedKey, SpireLoungeTags.ListedValue);
            AddEqualFilter(SpireLoungeTags.StageKey, SpireLoungeTags.StageNewRun);
            AddEqualFilter(SpireLoungeTags.VersionKey, GameVersionCompat.GetCurrentVersionTag());
            AddEqualFilter(SpireLoungeTags.ModHashKey, modHash);
            if (maxPlayers.HasValue)
            {
                AddEqualFilter(SpireLoungeTags.MaxPlayersKey, maxPlayers.Value.ToString());
            }
            SteamMatchmaking.AddRequestLobbyListDistanceFilter(region);
            SteamMatchmaking.AddRequestLobbyListFilterSlotsAvailable(1);
            SteamMatchmaking.AddRequestLobbyListResultCountFilter(50);

            using var callResult = new SteamCallResult<LobbyMatchList_t>(SteamMatchmaking.RequestLobbyList(), cancelToken);
            LobbyMatchList_t result = await callResult.Task;

            ulong myId = SteamUser.GetSteamID().m_SteamID;
            long now = SteamUtils.GetServerRealTime();
            string normalizedLanguage = MatchTags.NormalizeTag(language);
            var rejected = new List<string>();
            for (int i = 0; i < result.m_nLobbiesMatching; i++)
            {
                CSteamID lobbyId = SteamMatchmaking.GetLobbyByIndex(i);
                string? reason = SpireLoungeTags.RejectReason(
                    key => SteamMatchmaking.GetLobbyData(lobbyId, key) ?? string.Empty,
                    lobbyId.m_SteamID, myId, now, gameModes, normalizedLanguage,
                    (mode, ascension) => AscensionSearchFilter.For(preferredAscensionFor(mode), mode).Allows(ascension));

                ulong.TryParse(SteamMatchmaking.GetLobbyData(lobbyId, SpireLoungeTags.HostIdKey), out ulong hostId);
                if (reason == null && (BanListStore.IsBanned(hostId) || BanTagSync.IsLocalPlayerBannedFromLobby(lobbyId)))
                {
                    reason = "banned";
                }
                if (reason != null)
                {
                    rejected.Add(reason);
                    continue;
                }
                lobbies.Add(new MatchLobbyInfo(
                    lobbyId, new CSteamID(hostId), string.Empty, SteamMatchmaking.GetNumLobbyMembers(lobbyId),
                    SteamMatchmaking.GetLobbyMemberLimit(lobbyId), MatchTags.KindFresh));
            }
            Log.Info($"[sts2_matchmaker] Spire Lounge search (region={region}) returned {result.m_nLobbiesMatching} lobbies, {lobbies.Count} usable"
                + (rejected.Count > 0 ? $" (skipped: {string.Join(", ", rejected)})" : string.Empty));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn($"[sts2_matchmaker] Spire Lounge search failed, continuing without it: {ex.Message}");
        }
        return lobbies;
    }

    private static void AddEqualFilter(string key, string value) =>
        SteamMatchmaking.AddRequestLobbyListStringFilter(key, value, ELobbyComparison.k_ELobbyComparisonEqual);
}
