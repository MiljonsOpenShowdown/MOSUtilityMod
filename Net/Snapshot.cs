using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using Newtonsoft.Json.Linq;

namespace MOSUtilityMod.Net
{
    internal enum MapState
    {
        Open,
        Picked,
        Banned,
        Tiebreaker,
    }

    internal sealed class MapEntry
    {
        public string SongName;
        public string SongAuthorName;
        public string LevelAuthorName;
        public string Difficulty;
        public string Category;
        public string CoverUrl;
        public MapState State;
        public string ByPlayerName;
    }

    internal sealed class MatchInfo
    {
        public string RoundName;
        public int? MatchNumber;
        public string CoordinatorName;
        public int? BestOf;
        public string Player1;
        public string Player2;
        public int? Score1; // both null when the server sent no valid "score" pair
        public int? Score2;
    }

    /// <summary>
    /// A running timeout. <see cref="RemainingMs"/> is the time left when the server sent the message; the PC clock may be
    /// off, so the time left now is counted down from <see cref="ReceivedTicks"/> (a Stopwatch timestamp, thread-safe).
    /// </summary>
    internal sealed class TimeoutInfo
    {
        public string PlayerName;
        public int? Slot;
        public double RemainingMs;
        public long ReceivedTicks;

        public double RemainingNowMs() =>
            RemainingMs - (Stopwatch.GetTimestamp() - ReceivedTicks) * 1000.0 / Stopwatch.Frequency;
    }

    /// <summary>
    /// The map is about to start. <see cref="RemainingMs"/> is the time until the in-game count shows 0 when the server sent
    /// the message; counted down from <see cref="ReceivedTicks"/> like <see cref="TimeoutInfo"/>. May go negative.
    /// </summary>
    internal sealed class StartingInfo
    {
        public string SongName;
        public double RemainingMs;
        public long ReceivedTicks;

        public double RemainingNowMs() =>
            RemainingMs - (Stopwatch.GetTimestamp() - ReceivedTicks) * 1000.0 / Stopwatch.Frequency;
    }

    /// <summary>One server "state" message. Parsed tolerantly: unknown fields ignored, missing fields become null.</summary>
    internal sealed class Snapshot
    {
        public string MatchId;
        public string PoolName;
        public List<MapEntry> Maps; // null when the server sent "pool": null
        public MatchInfo Match;
        public TimeoutInfo Timeout; // null when no timeout is running
        public StartingInfo Starting; // null when no map is about to start

        /// <summary>Returns null for anything that is not a well-formed "state" message.</summary>
        public static Snapshot TryParse(string json)
        {
            var root = JObject.Parse(json);
            if (Str(root["type"]) != "state")
            {
                return null;
            }

            var snapshot = new Snapshot { MatchId = Str(root["taMatchId"]) };

            if (root["pool"] is JObject pool)
            {
                snapshot.PoolName = Str(pool["name"]);
                snapshot.Maps = new List<MapEntry>();
                if (pool["maps"] is JArray maps)
                {
                    foreach (var token in maps)
                    {
                        if (token is JObject map)
                        {
                            snapshot.Maps.Add(new MapEntry
                            {
                                SongName = Str(map["songName"]),
                                SongAuthorName = Str(map["songAuthorName"]),
                                LevelAuthorName = Str(map["levelAuthorName"]),
                                Difficulty = Difficulty(map["difficulty"]),
                                Category = Str(map["category"]),
                                CoverUrl = Str(map["coverURL"]),
                                State = State(Str(map["state"])),
                                ByPlayerName = Str(map["byPlayerName"]),
                            });
                        }
                    }
                }
            }

            if (root["match"] is JObject match)
            {
                var info = new MatchInfo
                {
                    RoundName = Str(match["roundName"]),
                    MatchNumber = Int(match["matchNumber"]),
                    CoordinatorName = Str(match["coordinatorName"]),
                    BestOf = Int(match["bestOf"]),
                };

                if (match["players"] is JArray players)
                {
                    foreach (var token in players)
                    {
                        if (!(token is JObject player))
                        {
                            continue;
                        }

                        var name = Str(player["name"]);
                        switch (Int(player["slot"]))
                        {
                            case 1: info.Player1 = name; break;
                            case 2: info.Player2 = name; break;
                        }
                    }
                }

                if (match["score"] is JArray score && score.Count == 2)
                {
                    var s1 = Int(score[0]);
                    var s2 = Int(score[1]);
                    if (s1.HasValue && s2.HasValue)
                    {
                        info.Score1 = s1;
                        info.Score2 = s2;
                    }
                }

                snapshot.Match = info;
            }

            // Stopwatch, not UnityEngine.Time: this runs on the socket worker thread.
            if (root["timeout"] is JObject timeout)
            {
                var remaining = Dbl(timeout["remainingMs"]);
                if (remaining.HasValue && remaining.Value > 0)
                {
                    snapshot.Timeout = new TimeoutInfo
                    {
                        PlayerName = Str(timeout["playerName"]),
                        Slot = Int(timeout["slot"]),
                        RemainingMs = remaining.Value,
                        ReceivedTicks = Stopwatch.GetTimestamp(),
                    };
                }
            }

            if (root["starting"] is JObject starting)
            {
                var remaining = Dbl(starting["remainingMs"]);
                if (remaining.HasValue)
                {
                    snapshot.Starting = new StartingInfo
                    {
                        SongName = Str(starting["songName"]),
                        RemainingMs = remaining.Value,
                        ReceivedTicks = Stopwatch.GetTimestamp(),
                    };
                }
            }

            return snapshot;
        }

        private static string Str(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
            {
                return null;
            }

            var value = token.Type == JTokenType.String ? (string)token : token.ToString();
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }

        private static double? Dbl(JToken token)
        {
            double value;
            if (token == null)
            {
                return null;
            }

            if (token.Type == JTokenType.Integer || token.Type == JTokenType.Float)
            {
                value = (double)token;
            }
            else if (!(token.Type == JTokenType.String && double.TryParse((string)token, NumberStyles.Float, CultureInfo.InvariantCulture, out value)))
            {
                return null;
            }

            return double.IsNaN(value) || double.IsInfinity(value) ? (double?)null : value;
        }

        private static int? Int(JToken token)
        {
            if (token == null)
            {
                return null;
            }

            if (token.Type == JTokenType.Integer)
            {
                return (int)token;
            }

            if (token.Type == JTokenType.Float)
            {
                return (int)Math.Round((double)token);
            }

            return token.Type == JTokenType.String && int.TryParse((string)token, out var parsed) ? parsed : (int?)null;
        }

        // Server sends the enum name ("ExpertPlus"); numbers are tolerated as BeatmapDifficulty ordinals.
        private static string Difficulty(JToken token)
        {
            if (token != null && token.Type == JTokenType.Integer)
            {
                switch ((int)token)
                {
                    case 0: return "Easy";
                    case 1: return "Normal";
                    case 2: return "Hard";
                    case 3: return "Expert";
                    case 4: return "Expert+";
                }
            }

            var text = Str(token);
            return string.Equals(text, "ExpertPlus", StringComparison.OrdinalIgnoreCase) ? "Expert+" : text;
        }

        private static MapState State(string value)
        {
            switch (value?.ToLowerInvariant())
            {
                case "picked": return MapState.Picked;
                case "banned": return MapState.Banned;
                case "tiebreaker": return MapState.Tiebreaker;
                default: return MapState.Open;
            }
        }
    }
}
