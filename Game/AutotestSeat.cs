using System.Reflection;
using Keen.Game2.Simulation.RuntimeSystems.Saves;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable;
using Keen.Game2.Simulation.WorldObjects.Shared;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using SE2Core;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// 6D-1 autotest only: the native seat requests the game's own cockpit exit and entry use, on the server entities.
/// <list type="bullet">
/// <item>Stand up: <c>ISeat.TryClearPilotAsync</c> (the same story the client cockpit exit sends; it saves nothing).</item>
/// <item>Sit back down: <c>TrySetPilotAsync</c> into the pilot's own cockpit, only while autosave is verifiably off: the
/// native seat entry calls the cockpit-entry autosave (<c>SaveSessionComponent.AutosaveOnCockpitEntry</c>), which saves
/// the world when <c>EnableAutosave</c> and the save configuration's <c>AutoSaveEnabled</c> are both on.</item>
/// </list>
/// Nothing else is written: no input, no position, no world setting.
/// </summary>
internal static class AutotestSeat
{
    /// <summary>Why a re-seat must not be requested now (it could save the world); null when autosave is off.</summary>
    public static string? ReseatRefusal(Session server)
    {
        try
        {
            if (server.SessionComponents.TryGet<SaveSessionComponent>() is not { } saves)
                return "save system not found (autosave state unknown)";
            if (!saves.EnableAutosave)
                return null;
            var config = typeof(SaveSessionComponent).GetField("_configuration", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(saves) as SaveCoreConfiguration;
            if (config == null)
                return "autosave configuration not readable";
            return config.AutoSaveEnabled ? "world autosave is on (a re-seat would save the world): turn it off in Load game, this world's settings (the Options autosave switch only sets new worlds)" : null;
        }
        catch (Exception ex) { return $"autosave state not readable ({ex.GetType().Name})"; }
    }

    /// <summary>Offline game host: the members read here exist. Null when met.</summary>
    internal static string? Bindings() =>
        typeof(SaveSessionComponent).GetField("_configuration", BindingFlags.NonPublic | BindingFlags.Instance)?.FieldType != typeof(SaveCoreConfiguration)
            ? "SaveSessionComponent._configuration" : null;

    public static bool Seated(Entity pilot) => pilot.Components.OfType<SeatableComponent>().FirstOrDefault()?.CurrentSeat != null;

    /// <summary>Stand the seated pilot up through its seat's native request. Null when requested.</summary>
    public static string? Stand(Entity pilot)
    {
        if (pilot.Components.OfType<SeatableComponent>().FirstOrDefault()?.CurrentSeat is not SeatComponent seat)
            return "pilot not seated";
        _ = seat.TryClearPilotAsync();
        DiagLog.Event("autotest.seat", $"request=stand seat={seat.Entity.DEntity}", pilot.DEntity.ToString());
        return null;
    }

    /// <summary>Seat the standing pilot back in <paramref name="cockpit"/> (autosave off only). Null when requested.</summary>
    public static string? Sit(Session server, Entity pilot, Entity cockpit)
    {
        if (ReseatRefusal(server) is { } refusal)
            return refusal;
        if (Seated(pilot))
            return "pilot already seated";
        if (cockpit.Components.OfType<SeatComponent>().FirstOrDefault() is not { } seat || !server.IsEntityInScene(cockpit))
            return "cockpit not found";
        if (seat.Pilot != null)
            return "cockpit occupied";
        _ = seat.TrySetPilotAsync(pilot);
        DiagLog.Event("autotest.seat", $"request=sit seat={seat.Entity.DEntity}", pilot.DEntity.ToString());
        return null;
    }
}
