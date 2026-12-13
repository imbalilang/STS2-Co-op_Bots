using System.Collections;
using HarmonyLib;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Game;

internal static class EventFixtures
{
    // v0.115 stores each seat's event and its current option task together.
    internal static void AddEvent(this EventSynchronizer sync, EventModel model)
    {
        var states = (IList)AccessTools.Field(typeof(EventSynchronizer), "_playerEvents").GetValue(sync)!;
        var stateType = states.GetType().GetGenericArguments()[0];
        var state = Activator.CreateInstance(stateType, nonPublic: true)!;
        AccessTools.Field(stateType, "eventModel").SetValue(state, model);
        states.Add(state);
    }
}
