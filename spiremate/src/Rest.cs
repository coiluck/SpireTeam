using System.Linq;
using SpireHost.Driver;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game.Sync;

namespace SpireMate;

internal sealed partial class Team
{
    private object? lastRest;
    private bool Rest()
    {
        var sync = Manager.RestSiteSynchronizer;
        var options = sync.GetOptionsForPlayer(Bot);
        if (options.Count == 0) return false;
        bool low = Bot.Creature.CurrentHp * 2 < Bot.Creature.MaxHp;
        var ctx = new RestContext { Options = options,
            Successes = Run.CurrentMapPointHistoryEntry?.GetEntry(Bot.NetId).RestSiteChoices.Count ?? 0 };
        var d = new Decision(DecisionKind.Rest, null, Seat, context: ctx);
        for (int i = 0; i < options.Count; i++)
            if (options[i].IsEnabled) d.Add(Verb.ChooseOption, Seat, GameRef.OfRestOption(options[i], i));
        if (ctx.Successes > 0) d.Add(Verb.Proceed, Seat);
        if (!Query(d, out var pick)) return true;
        var index = pick?.Source.Index ?? Enumerable.Range(0, options.Count).Where(i => options[i].IsEnabled)
            .OrderByDescending(i => options[i].OptionId switch
            {
                "HEAL" => low ? 100 : 20,
                "SMITH" => 60,
                "MEND" => Run.Players.Any(p => p != Bot && p.Creature.CurrentHp * 3 < p.Creature.MaxHp) ? 80 : 5,
                "DIG" or "LIFT" => 55,
                _ => 30
            }).FirstOrDefault(-1);
        if (index < 0) Send(new RestSiteSkippedMessage { Location = Location });
        else if (!ReferenceEquals(lastRest, options[index]))
        {
            lastRest = options[index];
            Entry.Info("Rest " + options[index].OptionId);
            var key = options[index].OptionId;
            Note(T("篝火  ", "Rest site  ") + (key switch
            {
                "SMITH" => T("锻造", "Smith"), "HEAL" => T("休息", "Heal"), "MEND" => T("修补", "Mend"),
                "DIG" => T("挖掘", "Dig"), "LIFT" => T("举重", "Lift"), _ => key
            }));
            Send(new OptionIndexChosenMessage { type = OptionIndexType.RestSite, optionIndex = (uint)index, location = Location });
        }
        return true;
    }
}
