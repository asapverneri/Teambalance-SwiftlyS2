using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Events;
using SwiftlyS2.Shared.GameEventDefinitions;
using SwiftlyS2.Shared.Misc;
using SwiftlyS2.Shared.Players;
using SwiftlyS2.Shared.Plugins;
using SwiftlyS2.Shared.SchemaDefinitions;
using System.Text;

namespace TeamBalance;

[PluginMetadata(Id = "TeamBalance", Version = "1.0.1", Name = "TeamBalance", Author = "verneri", Description = "Automatic teambalance")]
public partial class TeamBalance(ISwiftlyCore core) : BasePlugin(core) {

    private PluginConfig _config = null!;

    private Dictionary<ulong, int> PlayerKills = new();
    private Dictionary<ulong, int> PlayerDeaths = new();

    public override void Load(bool hotReload)
    {
        const string ConfigFileName = "config.jsonc";
        const string ConfigSection = "TeamBalance";

        Core.Configuration
            .InitializeJsonWithModel<PluginConfig>(ConfigFileName, ConfigSection)
            .Configure(cfg => cfg.AddJsonFile(
                Core.Configuration.GetConfigPath(ConfigFileName),
                optional: false,
                reloadOnChange: true));

        ServiceCollection services = new();
        services.AddSwiftly(Core)
            .AddOptionsWithValidateOnStart<PluginConfig>()
            .BindConfiguration(ConfigSection);

        var provider = services.BuildServiceProvider();
        _config = provider.GetRequiredService<IOptions<PluginConfig>>().Value;

        Core.GameEvent.HookPost<EventRoundEnd>(OnRoundEnd);
        Core.GameEvent.HookPost<EventRoundPrestart>(OnRoundPreStart);
        Core.GameEvent.HookPost<EventPlayerDeath>(OnPlayerDeath);

        Core.Event.OnMapLoad += OnMapLoad;

        if (string.IsNullOrEmpty(_config.BalanceMode) ||
            (_config.BalanceMode != "TopScore" &&
             _config.BalanceMode != "StoredStats" &&
             _config.BalanceMode != "Random"))
        {
            Core.Logger.LogWarning("Invalid BalanceMode detected. Defaulting to 'Random'. Please check the Github readme.");
            _config.BalanceMode = "Random";
        }

        Core.Scheduler.DelayBySeconds(10, () =>
        {
            var convar = Core.ConVar.Find<bool>("mp_autoteambalance");
            if (convar != null)
                convar.Value = false;
        });

        Core.Logger.LogInformation("Loaded");
    }

    public override void Unload() { }

    private void OnMapLoad(IOnMapLoadEvent @event)
    {
        TeamWins[Team.T] = 0;
        TeamWins[Team.CT] = 0;

        if (_config.BalanceMode == "StoredStats")
        {
            PlayerKills.Clear();
            PlayerDeaths.Clear();
        }
    }

    private HookResult OnRoundEnd(EventRoundEnd @event)
    {
        Team winningTeam = (Team)@event.Winner;

        if (winningTeam == Team.T || winningTeam == Team.CT)
        {
            TeamWins[winningTeam]++;
        }

        return HookResult.Continue;
    }

    private HookResult OnRoundPreStart(EventRoundPrestart @event)
    {
        if (_config.EnableScramble)
        {
            int winDifference = Math.Abs(TeamWins[Team.T] - TeamWins[Team.CT]);
            if (winDifference >= _config.WinsBeforeScramble)
            {
                ScrambleTeams();
                Core.PlayerManager.SendChat(Core.Localizer["teams.scrambled"]);
            }
        }

        Balance();
        return HookResult.Continue;
    }

    private HookResult OnPlayerDeath(EventPlayerDeath @event)
    {
        if (@event == null)
            return HookResult.Continue;

        if (_config.BalanceMode != "StoredStats")
            return HookResult.Continue;

        var victim = @event.Accessor.GetPlayer("userid");
        var attacker = @event.Accessor.GetPlayer("attacker");

        if (victim == null || !victim.IsValid)
            return HookResult.Continue;

        if (attacker == null || !attacker.IsValid)
            return HookResult.Continue;

        if (attacker == victim)
            return HookResult.Continue;

        if (PlayerDeaths.ContainsKey(victim.SteamID))
            PlayerDeaths[victim.SteamID]++;
        else
            PlayerDeaths[victim.SteamID] = 1;

        if (PlayerKills.ContainsKey(attacker.SteamID))
            PlayerKills[attacker.SteamID]++;
        else
            PlayerKills[attacker.SteamID] = 1;

        return HookResult.Continue;
    }

    private void Balance()
    {
        var tPlayers = GetTPlayers();
        var ctPlayers = GetCTPlayers();

        if (Math.Abs(tPlayers.Count - ctPlayers.Count) <= _config.AllowedDifference)
            return;

        bool isTeamUnbalanced = tPlayers.Count > ctPlayers.Count;
        var biggerTeam = isTeamUnbalanced ? tPlayers : ctPlayers;
        var smallerTeam = isTeamUnbalanced ? ctPlayers : tPlayers;
        var targetTeam = isTeamUnbalanced ? Team.CT : Team.T;

        int difference = biggerTeam.Count - smallerTeam.Count;
        int playersToMove = Math.Min(
            difference - _config.AllowedDifference,
            (biggerTeam.Count - smallerTeam.Count) / 2);

        playersToMove = Math.Max(0, playersToMove);

        if (playersToMove <= 0)
            return;

        switch (_config.BalanceMode)
        {
            case "TopScore":
                biggerTeam = biggerTeam.OrderByDescending(p => p.Controller.Score).ToList();
                break;

            case "StoredStats":
                biggerTeam = biggerTeam.OrderByDescending(p =>
                {
                    int kills = PlayerKills.TryGetValue(p.SteamID, out var k) ? k : 0;
                    int deaths = PlayerDeaths.TryGetValue(p.SteamID, out var d) ? d : 0;
                    return kills - deaths;
                }).ToList();
                break;

            case "Random":
            default:
                var random = new Random();
                biggerTeam = biggerTeam.OrderBy(_ => random.Next()).ToList();
                break;
        }

        for (int i = 0; i < playersToMove; i++)
        {
            var player = biggerTeam[i];
            player.SwitchTeam(targetTeam);
            player.SendChat(Core.Localizer["player.moved"]);
        }
    }

    private void ScrambleTeams()
    {
        var players = GetAllPlayers();

        TeamWins[Team.T] = 0;
        TeamWins[Team.CT] = 0;

        if (players.Count < _config.PlayersBeforeScramble)
            return;

        var random = new Random();
        players = players.OrderBy(_ => random.Next()).ToList();

        int half = players.Count / 2;
        for (int i = 0; i < players.Count; i++)
        {
            players[i].SwitchTeam(i < half ? Team.T : Team.CT);
        }
    }

    // 🔧 FIX (FOR BOTS)
    private List<IPlayer> GetAllPlayers()
    {
        return Core.PlayerManager.GetAllPlayers()
            .Where(p =>
                p != null &&
                p.IsValid &&
                p.Controller != null &&
                !p.Controller.IsHLTV &&
                p.Controller.TeamNum != 0 &&
                p.Controller.TeamNum != 1 &&
                p.Controller.Connected == PlayerConnectedState.PlayerConnected
            )
            .ToList();
    }

    private List<IPlayer> GetTPlayers()
    {
        return Core.PlayerManager.GetAllPlayers()
            .Where(p => !p.Controller.IsHLTV &&
                        p.Controller.TeamNum == 2 &&
                        p.Controller.Connected == PlayerConnectedState.PlayerConnected)
            .ToList();
    }

    private List<IPlayer> GetCTPlayers()
    {
        return Core.PlayerManager.GetAllPlayers()
            .Where(p => !p.Controller.IsHLTV &&
                        p.Controller.TeamNum == 3 &&
                        p.Controller.Connected == PlayerConnectedState.PlayerConnected)
            .ToList();
    }

    private Dictionary<Team, int> TeamWins = new()
    {
        { Team.T, 0 },
        { Team.CT, 0 }
    };

    private void DebugMode(string message)
    {
        if (_config.DebugMode)
        {
            Core.Logger.LogInformation($"[DEBUG] {message}");
        }
    }
}
