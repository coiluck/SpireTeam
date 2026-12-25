// From SpireAdvisor e4e55d5, Game/Capture.cs (MIT). Stop copied listeners on preview cards.
using System;
using System.Reflection;
using System.Collections.Generic;
using HarmonyLib;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Runs;
using SpireHost.Driver;
namespace SpireTeam;
[HarmonyPatch(typeof(CardModel), "DeepCloneFields")]
public static class PreviewCloneGuard
{
    private static readonly FieldInfo[] CardDelegateFields = DiscoverCardDelegateFields();
    [ThreadStatic] private static bool _active;
    [ThreadStatic] private static HashSet<CardModel>? _liveCards;

    public readonly struct Scope : IDisposable
    {
        private readonly bool _prevActive;
        private readonly HashSet<CardModel>? _prevLive;

        public Scope(HashSet<CardModel> liveCards)
        {
            _prevActive = _active;
            _prevLive = _liveCards;
            _active = true;
            _liveCards = liveCards;
        }

        public void Dispose()
        {
            _active = _prevActive;
            _liveCards = _prevLive;
        }
    }

    public static Scope Enter(Decision d)
    {
        HashSet<CardModel> live = new HashSet<CardModel>(ReferenceEqualityComparer.Instance);
        RunState? run = d.Episode?.Run;
        if (run != null)
        {
            for (int i = 0; i < run.Players.Count; i++)
            {
                Player p = run.Players[i];
                if (p.Deck != null)
                {
                    foreach (CardModel c in p.Deck.Cards) live.Add(c);
                }
                if (p.PlayerCombatState != null)
                {
                    foreach (CardModel c in p.PlayerCombatState.AllCards) live.Add(c);
                }
            }
        }
        return new Scope(live);
    }

    private static FieldInfo[] DiscoverCardDelegateFields()
    {
        List<FieldInfo> list = new List<FieldInfo>();
        Type? cur = typeof(CardModel);
        while (cur != null && cur != typeof(object))
        {
            foreach (FieldInfo fi in cur.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (typeof(MulticastDelegate).IsAssignableFrom(fi.FieldType))
                {
                    list.Add(fi);
                }
            }
            cur = cur.BaseType;
        }
        return list.ToArray();
    }

    private static void Prefix(CardModel __instance)
    {
        if (!_active || (_liveCards != null && _liveCards.Contains(__instance)))
        {
            return;
        }
        for (int i = 0; i < CardDelegateFields.Length; i++)
        {
            CardDelegateFields[i].SetValue(__instance, null);
        }
    }
}
