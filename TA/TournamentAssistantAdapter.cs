using System;
using System.Collections;
using System.Reflection;
using HMUI;

namespace MOSUtilityMod.TA
{
    /// <summary>
    /// The only place that touches TournamentAssistant. Read-only reflection: no patches, no writes, no TA compile-time reference.
    /// Verified identical in TA 1.3.3 (BS 1.40.8 and 1.29.1) and TA 1.2.4 (BS 1.41.1):
    ///   TournamentAssistant.UI.FlowCoordinators.RoomCoordinator (internal) : HMUI.FlowCoordinator
    ///     public PluginClient Client { get; }
    ///   TournamentAssistant.PluginClient : TournamentAssistantShared.TAClient
    ///     public string SelectedTournament { get; }
    ///     public StateManager StateManager { get; }            (declared on TAClient)
    ///   TournamentAssistantShared.StateManager
    ///     public string GetSelfGuid()
    ///     public List&lt;Match&gt; GetMatches(string tournamentId)
    ///   TournamentAssistantShared.Models.Match
    ///     public string Guid { get; }
    ///     public List&lt;string&gt; AssociatedUsers { get; }
    /// If TA renames any of these, add the new name to the candidate arrays below.
    /// </summary>
    internal sealed class TournamentAssistantAdapter
    {
        private static readonly string[] RoomCoordinatorTypeNames = { "TournamentAssistant.UI.FlowCoordinators.RoomCoordinator" };
        private static readonly string[] PluginClientTypeNames = { "TournamentAssistant.PluginClient" };
        private static readonly string[] StateManagerTypeNames = { "TournamentAssistantShared.StateManager" };
        private static readonly string[] MatchTypeNames = { "TournamentAssistantShared.Models.Match" };

        private const BindingFlags Instance = BindingFlags.Public | BindingFlags.Instance;
        private const int MaxFlowDepth = 32;

        private readonly Type _roomType;
        private readonly PropertyInfo _roomClient;
        private readonly PropertyInfo _clientStateManager;
        private readonly PropertyInfo _clientSelectedTournament;
        private readonly MethodInfo _getSelfGuid;
        private readonly MethodInfo _getMatches;
        private readonly PropertyInfo _matchGuid;
        private readonly PropertyInfo _matchUsers;
        private readonly object[] _oneArg = new object[1];
        private bool _readFailureLogged;

        public TournamentAssistantAdapter()
        {
            try
            {
                var assembly = FindAssembly("TournamentAssistant");
                if (assembly == null)
                {
                    Plugin.Log.Warn("TournamentAssistant assembly not loaded; panel disabled.");
                    return;
                }

                _roomType = FindType(assembly, RoomCoordinatorTypeNames);
                var clientType = FindType(assembly, PluginClientTypeNames);
                var stateManagerType = FindType(assembly, StateManagerTypeNames);
                var matchType = FindType(assembly, MatchTypeNames);

                _roomClient = _roomType?.GetProperty("Client", Instance);
                _clientStateManager = clientType?.GetProperty("StateManager", Instance);
                _clientSelectedTournament = clientType?.GetProperty("SelectedTournament", Instance);
                _getSelfGuid = stateManagerType?.GetMethod("GetSelfGuid", Instance, null, Type.EmptyTypes, null);
                _getMatches = stateManagerType?.GetMethod("GetMatches", Instance, null, new[] { typeof(string) }, null);
                _matchGuid = matchType?.GetProperty("Guid", Instance);
                _matchUsers = matchType?.GetProperty("AssociatedUsers", Instance);

                IsAvailable = _roomType != null && typeof(FlowCoordinator).IsAssignableFrom(_roomType)
                    && _roomClient != null && _clientStateManager != null && _clientSelectedTournament != null
                    && _getSelfGuid != null && _getMatches != null && _matchGuid != null && _matchUsers != null;

                if (!IsAvailable)
                {
                    Plugin.Log.Warn("TournamentAssistant members not found (TA version changed?); panel disabled. "
                        + $"room={_roomType != null} client={_roomClient != null} stateManager={_clientStateManager != null} "
                        + $"selectedTournament={_clientSelectedTournament != null} selfGuid={_getSelfGuid != null} "
                        + $"getMatches={_getMatches != null} matchGuid={_matchGuid != null} associatedUsers={_matchUsers != null}");
                }
            }
            catch (Exception ex)
            {
                IsAvailable = false;
                Plugin.Log.Warn($"Failed to inspect TournamentAssistant; panel disabled: {ex.Message}");
            }
        }

        public bool IsAvailable { get; }

        /// <summary>Walks the active flow-coordinator chain from <paramref name="root"/> and returns TA's room coordinator if it is active.</summary>
        public FlowCoordinator FindActiveRoom(FlowCoordinator root)
        {
            if (!IsAvailable)
            {
                return null;
            }

            var current = root;
            for (int depth = 0; current != null && depth < MaxFlowDepth; depth++)
            {
                if (_roomType.IsInstanceOfType(current))
                {
                    return current.isActivated ? current : null;
                }

                current = current.childFlowCoordinator;
            }

            return null;
        }

        /// <summary>
        /// Finds the TA match whose AssociatedUsers contains the local user's guid.
        /// Returns false on a transient read failure (TA mutates its lists on its network thread); the caller keeps its previous value.
        /// </summary>
        public bool TryGetLocalMatchGuid(FlowCoordinator room, out string matchGuid)
        {
            matchGuid = null;
            try
            {
                var client = _roomClient.GetValue(room);
                if (client == null)
                {
                    return true;
                }

                var stateManager = _clientStateManager.GetValue(client);
                var tournamentId = _clientSelectedTournament.GetValue(client) as string;
                if (stateManager == null || string.IsNullOrEmpty(tournamentId))
                {
                    return true;
                }

                var selfGuid = _getSelfGuid.Invoke(stateManager, null) as string;
                if (string.IsNullOrEmpty(selfGuid))
                {
                    return true;
                }

                _oneArg[0] = tournamentId;
                var matches = _getMatches.Invoke(stateManager, _oneArg) as IList;
                _oneArg[0] = null;
                if (matches == null)
                {
                    return true;
                }

                // Index loops instead of foreach so a concurrent modification cannot throw from an enumerator.
                for (int i = 0; i < matches.Count; i++)
                {
                    var match = matches[i];
                    if (match == null || !(_matchUsers.GetValue(match) is IList users))
                    {
                        continue;
                    }

                    for (int u = 0; u < users.Count; u++)
                    {
                        if (users[u] as string == selfGuid)
                        {
                            matchGuid = _matchGuid.GetValue(match) as string;
                            return true;
                        }
                    }
                }

                return true;
            }
            catch (Exception ex)
            {
                _oneArg[0] = null;
                if (!_readFailureLogged)
                {
                    _readFailureLogged = true;
                    Plugin.Log.Debug($"Transient TournamentAssistant read failure (further ones not logged): {ex.GetType().Name}: {ex.Message}");
                }

                return false;
            }
        }

        private static Assembly FindAssembly(string name)
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly.GetName().Name == name)
                {
                    return assembly;
                }
            }

            return null;
        }

        private static Type FindType(Assembly assembly, string[] candidates)
        {
            foreach (var name in candidates)
            {
                var type = assembly.GetType(name, false);
                if (type != null)
                {
                    return type;
                }
            }

            return null;
        }
    }
}
