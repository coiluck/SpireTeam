// Menu loop prevention and the free-mode masks follow spire/cycle.py and
// spire/removal.py by YuuLuo. Only a confirmed previous action advances the path.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using static SpireTeam.Neural.Layout_UNIVERSAL;

namespace SpireTeam.Neural;

internal sealed partial class Observation
{
    internal sealed class CycleMemory
    {
        private readonly List<(string Key,int Action)> path = [];
        private readonly Dictionary<string,List<int>> bans = new();
        private readonly HashSet<(string Key,int Action)> openers = [];
        private readonly HashSet<string> cards = [];
        private (int,int,int,int,int,int) room;
        private string? pending;
        private HashSet<int>? dialogue;

        private static string Key(float[][] values)
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (var v in values)
            {
                hash.AppendData(BitConverter.GetBytes(v.Length));
                hash.AppendData(MemoryMarshal.AsBytes(v.AsSpan()));
            }
            return Convert.ToHexString(hash.GetHashAndReset());
        }

        internal void Observe(Observation obs,int previous,float[] history,params float[][] encoded)
        {
            var g=obs.global;
            var here=(obs.episode,g[8],g[11],g[13],g[14],g[15]);
            if (here!=room)
            {
                room=here;
                pending=null;
                path.Clear();
                bans.Clear();
                openers.Clear();
                cards.Clear();
            }
            if (pending!=null && previous>=0)
            {
                if (dialogue?.Contains(previous)==true) path.Clear();
                else path.Add((pending,previous));
            }
            pending=null;
            dialogue=null;
            int n=obs.tables[Actions].Length;
            var pot=obs.potionBan ? obs.PotionDiscards() : [];
            var slots=history.AsSpan(history.Length-6);
            if (g[19]!=0 || !Menu.Contains(g[0]))
            {
                path.Clear();
                if (pot.Count<n)
                    for (int j=0;j<Math.Min(6,pot.Count);j++) slots[j]=pot[j]+1;
                return;
            }

            var key=Key(encoded);
            pending=key;
            if (g[0]==6 && g[31]==_architect_event_id)
            {
                dialogue=[];
                foreach (var (i,option) in obs.OptionActions())
                    if (option[0]==OptionKind_EVENT_OPTION && option[3]==_architect_dialogue_id) dialogue.Add(i);
            }
            if (g[0]==5)
            {
                if (path.Count>0) openers.Add(path[^1]);
                if (cards.Add(key) && cards.Count>=2)
                    foreach (var (k,a) in openers) if (bans.TryGetValue(k,out var old)) old.Remove(a);
            }

            int cycle=path.FindIndex(p=>p.Key==key);
            if (!bans.TryGetValue(key,out var banned)) banned=[];
            if (cycle>=0)
            {
                int action=path[cycle].Action;
                if (!banned.Contains(action) && banned.Count<6) banned.Add(action);
                bans[key]=banned;
                path.RemoveRange(cycle,path.Count-cycle);
            }

            if (g[0]==3 && g[1]==CardSelectSub_DECK_REMOVAL && g[28]<5 &&
                obs.Removal() is int row && !banned.Contains(row))
            {
                slots[0]=-row-1;
                int p=1;
                foreach (int i in banned.Concat(pot).Distinct().Where(i=>i!=row).Take(5)) slots[p++]=i+1;
                return;
            }
            var mask=obs.CancelChoices().Concat(banned).Distinct().Take(6).ToList();
            if (mask.Count>=n) return;
            if (obs.rewardBan && g[0]==4)
            {
                var more=obs.RewardOrder(mask);
                if (mask.Count+more.Count<n) mask.AddRange(more.Take(6-mask.Count));
            }
            foreach (int i in pot)
                if (mask.Count<Math.Min(6,n-1) && !mask.Contains(i)) mask.Add(i);
            for (int i=0;i<mask.Count;i++) slots[i]=mask[i]+1;
        }
    }

    private List<int> WithVerb(int verb) =>
        Enumerable.Range(0,tables[Actions].Length).Where(i=>tables[Actions][i][0]==verb).ToList();

    private IEnumerable<(int Index,int[] Row)> OptionActions()
    {
        foreach (int i in WithVerb(Verb_CHOOSE_OPTION))
        {
            var a=tables[Actions][i];
            if (a[2]==Options && (uint)a[3]<tables[Options].Length) yield return (i,tables[Options][a[3]]);
        }
    }

    private int? Removal()
    {
        var select=WithVerb(Verb_SELECT_CARD);
        if (global[29]>=global[28] || select.Count==0)
            return WithVerb(Verb_CONFIRM_SELECTION).Cast<int?>().FirstOrDefault();
        int role=tables[Seats].FirstOrDefault(row=>row[0]==global[5])?[1] ?? -1;
        int[] classes=Classes(role);
        return select.MinBy(i=>
        {
            var card=tables[Cards][tables[Actions][i][3]];
            int id=card[4];
            bool known=(uint)id<Rating.Length && Rating[id]>=0;
            int cls=known?classes[id]:3;
            return (cls,cls==3 ? known?Rating[id]:3 : 0,cls==0?0:card[5],id,i);
        });
    }

    private List<int> CancelChoices()
    {
        if (global[0]!=3 || !CommitSub.Contains(global[1])) return [];
        var rows=WithVerb(Verb_CANCEL);
        if (global[1]==CardSelectSub_DECK_ENCHANT && global[28]>1 && global[29]<global[28] &&
            (_beneficial_enchants.Contains(global[60]) || tables[Cards].Any(c=>c[0]==9 && _beneficial_enchants.Contains(c[12]))))
        {
            var confirms=WithVerb(Verb_CONFIRM_SELECTION);
            if (rows.Count+confirms.Count<tables[Actions].Length) rows.AddRange(confirms);
        }
        return rows;
    }

    private IEnumerable<int> OwnedRelics() => tables[Relics].Where(x=>
        x[RelicCol_ZONE]==ItemZone_OWNED && x[RelicCol_SEAT]==global[5]).Select(x=>x[RelicCol_RELIC_ID]);

    private List<int> RewardOrder(List<int> excluded)
    {
        List<int> card=[], gold=[];
        bool beforeCard=false,beforeGold=false,blocked=OwnedRelics().Contains(_ectoplasm_id);
        foreach (var (i,opt) in OptionActions())
        {
            if (excluded.Contains(i) || opt[0]!=OptionKind_REWARD_ITEM || (opt[4]&65)!=0) continue;
            int key=opt[3];
            if (_rew_card_keys.Contains(key)) card.Add(i);
            else if (key==_rew_gold_key && !blocked) gold.Add(i);
            else if (key==_rew_relic_key && opt[7]==Relics && (uint)opt[8]<tables[Relics].Length)
            {
                int[] r=tables[Relics][opt[8]];
                if (r[RelicCol_ZONE]!=ItemZone_OFFER) continue;
                beforeCard|=_rew_target_relics.Contains(r[RelicCol_RELIC_ID]);
                beforeGold|=_rew_gold_relics.Contains(r[RelicCol_RELIC_ID]);
            }
        }
        var result=beforeCard ? card : [];
        if (beforeGold) result.AddRange(gold);
        return result;
    }

    private List<int> PotionDiscards()
    {
        var discards=WithVerb(Verb_DISCARD_POTION);
        if (discards.Count==0 || discards.Count==tables[Actions].Length || tables[Seats].Length==0) return [];
        int kind=global[0],seat=global[5];
        var owned=OwnedRelics().ToHashSet();
        if (owned.Overlaps(_pot_exempt_always) || (kind==8 && owned.Overlaps(_pot_exempt_rest)) ||
            owned.Overlaps(kind==2?_pot_exempt_combat:_pot_exempt_non_combat)) return [];
        int slots=tables[Seats][Math.Clamp(seat,0,tables[Seats].Length-1)][SeatCol_POTION_SLOTS];
        var pots=tables[Potions];
        if (pots.Count(p=>p[PotionCol_ZONE]==ItemZone_OWNED && p[PotionCol_SEAT]==seat)>=slots)
        {
            if ((kind!=2 && owned.Overlaps(_pot_exempt_non_combat_full)) || GainAlways.Contains(kind)) return [];
            if (GainOffer.Contains(kind) && (pots.Any(p=>p[PotionCol_ZONE]==ItemZone_OFFER) ||
                tables[Options].Any(o=>o[7]==Potions))) return [];
        }
        var brew=tables[Actions].Where(a=>a[0]==Verb_USE_POTION && a[2]==Potions &&
            (uint)a[3]<pots.Length && pots[a[3]][PotionCol_POTION_ID]==_entropic_brew_id).Select(a=>a[3]).ToHashSet();
        if (brew.Count==0) return discards;
        if (brew.Count!=1) return [];
        return discards.Where(i=>tables[Actions][i][2]==Potions && brew.Contains(tables[Actions][i][3])).ToList();
    }
}
