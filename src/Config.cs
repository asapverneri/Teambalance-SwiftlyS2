using System;
using System.Collections.Generic;
using System.Text;

namespace TeamBalance;
public class PluginConfig
{
    public int AllowedDifference { get; set; } = 1;

    public string BalanceMode { get; set; } = "Random";

    public string Line { get; set; } = "---------------------------------";

    public bool EnableScramble { get; set; } = true;

    public int PlayersBeforeScramble { get; set; } = 2;

    public int WinsBeforeScramble { get; set; } = 5;

    public string Line2 { get; set; } = "---------------------------------";

    public bool DebugMode { get; set; } = false;
}
