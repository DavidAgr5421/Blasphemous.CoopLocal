using Blasphemous.CoopLocal.MultiPlayer;
using Framework.FrameworkCore;
using Framework.Managers;
using Gameplay.GameControllers.Entities;
using Gameplay.GameControllers.Penitent;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Blasphemous.CoopLocal;

// Copia la progresion del anfitrion (habilidades, objetos poseidos, equipo y estadisticas permanentes) a un invitado
// online en su primer ingreso a la partida. Solo se ejecuta una vez por union fresca: el slot queda pendiente en
// HandleHandshakeRequest y se consume en SpawnSingleGuestPlayer. Nunca en respawn, cambio de escena o revive.
internal static class Player2ProgressionSync
{
    private static readonly HashSet<int> pendingFreshJoin = new HashSet<int>();

    internal static void MarkPendingFreshJoin(int coopSlot)
    {
        if (coopSlot > 0) pendingFreshJoin.Add(coopSlot);
    }

    internal static bool HasPendingFreshJoin(int coopSlot)
    {
        return pendingFreshJoin.Contains(coopSlot);
    }

    internal static bool TakePendingFreshJoin(int coopSlot)
    {
        return pendingFreshJoin.Remove(coopSlot);
    }

    // saveSlot debe ser el mismo que usa Player2StatsSync.EnsureSynced (PersistentManager.GetAutomaticSlot()).
    // Devuelve true si el baseline de estadisticas quedo escrito y guardado en saveSlot.
    internal static bool CopyFromHost(int coopSlot, Penitent p1, int saveSlot)
    {
        if (saveSlot < 0) saveSlot = CoopSaveManager.CurrentSlot;
        if (p1 == null || coopSlot <= 0 || saveSlot < 0) return false;
        if (CoopGameConfig.Slots[coopSlot].Device != CoopDeviceType.RemoteSteam) return false;

        try
        {
            PlayerCoopData pData = CoopSaveManager.GetSlotData(saveSlot).GetPlayer(coopSlot);

            // a. Habilidades. P1 guarda la rama elemental (VENENO/SANGRADO/ELECTRICO/MALDICION) como unlocks de
            //    Core.SkillManager con los mismos ids que Player2SkillManager.AllIds, asi que el bucle la cubre.
            int unlocked = 0;
            foreach (string id in Player2SkillManager.AllIds)
            {
                try
                {
                    bool on = Core.SkillManager != null && Core.SkillManager.IsSkillUnlocked(id);
                    pData.Skills[id] = on;
                    if (on) unlocked++;
                }
                catch (Exception ex)
                {
                    SwallowedExceptions.Report(ex, "Player2ProgressionSync.cs:skill");
                }
            }

            // b. Objetos poseidos (union con el inventario vanilla de P1). Guarda via CoopSaveManager.
            if (CoopSaveManager.CurrentSlot == saveSlot)
            {
                Player2InventoryManager.SyncAllVanillaInventoryToCoopPlayers();
            }

            // Re-resolve after the inventory sync: every write below must land in the live object that
            // Player2StatsSync.EnsureSynced reads (GetSlotData(saveSlot).GetPlayer(coopSlot)), even if the slot data
            // was reloaded from disk in between.
            pData = CoopSaveManager.GetSlotData(saveSlot).GetPlayer(coopSlot);
            MergeOwnedFromVanilla(pData);

            // c. Equipo: escritura directa de campos y un unico guardado al final.
            var inv = Core.InventoryManager;
            string prayerId = null;
            var beadIds = new List<string>();
            var relicIds = new List<string>();
            string heartId = null;

            if (inv != null)
            {
                var prayer = inv.GetPrayerInSlot(0);
                prayerId = prayer != null ? prayer.id : null;
                pData.EquippedPrayer = prayerId;
                if (!string.IsNullOrEmpty(prayerId)) pData.OwnedPrayers.Add(prayerId);

                // Solo se copian los engastes que P1 tiene disponibles (BeadSlots, maximo 8).
                int beadSlots = Mathf.Clamp((int)p1.Stats.BeadSlots.Final, 0, pData.EquippedBeads.Length);
                for (int i = 0; i < pData.EquippedBeads.Length; i++)
                {
                    string bead = null;
                    if (i < beadSlots)
                    {
                        var b = inv.GetRosaryBeadInSlot(i);
                        bead = b != null ? b.id : null;
                    }
                    pData.EquippedBeads[i] = bead;
                    if (!string.IsNullOrEmpty(bead))
                    {
                        pData.OwnedBeads.Add(bead);
                        beadIds.Add(bead);
                    }
                }

                for (int i = 0; i < pData.EquippedRelics.Length; i++)
                {
                    var r = inv.GetRelicInSlot(i);
                    string relic = r != null ? r.id : null;
                    pData.EquippedRelics[i] = relic;
                    if (!string.IsNullOrEmpty(relic))
                    {
                        pData.OwnedRelics.Add(relic);
                        relicIds.Add(relic);
                    }
                }

                // El corazon elemental equipado en P1 no se copia como espada: P2 gestiona sus corazones aparte.
                var sword = inv.GetSwordInSlot(0);
                string swordId = sword != null && !string.IsNullOrEmpty(sword.id) ? sword.id.TrimStart(':') : null;
                if (!string.IsNullOrEmpty(swordId) && !SwordElementalUpgrades.IsElementalHeart(swordId))
                {
                    pData.EquippedSword = swordId;
                    pData.OwnedSwords.Add(swordId);
                    heartId = swordId;
                }
                else
                {
                    pData.EquippedSword = null;
                }
            }

            // d. Estadisticas: baseline tomado de P1 (PermanentBonuses de todos los StatsTypes + FlaskHealth).
            //    Current* a -1 para que ApplySnapshot llene Life/Fervour/Flask al maximo ya con los bonus aplicados.
            //    La Purge del invitado se conserva. HasStatsSnapshot = true evita el primer sync diferido.
            EntityStats.StatsTypes[] allTypes = (EntityStats.StatsTypes[])Enum.GetValues(typeof(EntityStats.StatsTypes));
            foreach (EntityStats.StatsTypes type in allTypes)
            {
                var p1Attr = p1.Stats.GetByType(type);
                if (p1Attr == null) continue;
                pData.PermanentBonuses[type.ToString()] = p1Attr.PermanetBonus;
            }
            pData.FlaskHealthBonus = p1.Stats.FlaskHealth.PermanetBonus;
            pData.CurrentLife = -1f;
            pData.CurrentFervour = -1f;
            pData.CurrentFlask = -1f;
            pData.HasStatsSnapshot = true;

            // The snapshot that ApplySnapshot will read, as written (non-zero bonuses only) next to P1's real totals.
            var written = new List<string>();
            foreach (KeyValuePair<string, float> kv in pData.PermanentBonuses)
            {
                if (kv.Value != 0f) written.Add(kv.Key + ":" + kv.Value.ToString("F0"));
            }
            LogInfo(
                $"[Progression] P{coopSlot + 1} baseline written to save slot {saveSlot}: bonuses=[{string.Join(",", written.ToArray())}] " +
                $"flaskHealthBonus={pData.FlaskHealthBonus:F0} | P1 final: lifeMax={p1.Stats.Life.CurrentMax:F0} " +
                $"fervourMax={p1.Stats.Fervour.CurrentMax:F0} (fervourFinal={p1.Stats.Fervour.Final:F0}) " +
                $"beadSlots={p1.Stats.BeadSlots.Final:F0} flasks={p1.Stats.Flask.Final:F0} flaskHeal={p1.Stats.FlaskHealth.Final:F0}");

            // e. Un unico guardado del slot resuelto arriba (mismo slot para estadisticas, habilidades y objetos).
            CoopSaveManager.SaveSlot(saveSlot);

            LogInfo(
                $"[Progression] P{coopSlot + 1} copied from host: skills={unlocked}/{Player2SkillManager.AllIds.Length} " +
                $"prayer={prayerId ?? "-"} beads=[{string.Join(",", beadIds.ToArray())}] " +
                $"relics=[{string.Join(",", relicIds.ToArray())}] heart={heartId ?? "-"} " +
                $"fervourMax={p1.Stats.Fervour.CurrentMax:F0} flask={p1.Stats.Flask.Final:F0}");
            return true;
        }
        catch (Exception ex)
        {
            LogInfo($"[Progression] P{coopSlot + 1} copy from host failed: {ex.Message}");
            return false;
        }
    }

    // Runs right after Player2StatsSync.EnsureSynced on a fresh join. Counts (bead slots, flasks) are not affected by
    // equipment, so if the guest ended up with fewer than P1 (different base values) the bonus is raised by the
    // difference and persisted; otherwise P2 would have equipped beads without slots. Then logs the live read-back.
    internal static void ReconcileAfterApply(int coopSlot, Penitent p1, Penitent guest, int saveSlot)
    {
        if (p1 == null || guest == null || coopSlot <= 0 || saveSlot < 0) return;
        try
        {
            PlayerCoopData pData = CoopSaveManager.GetSlotData(saveSlot).GetPlayer(coopSlot);
            bool changed = false;
            changed |= RaiseToMatch(p1.Stats.BeadSlots, guest.Stats.BeadSlots, EntityStats.StatsTypes.BeadSlots, pData);
            changed |= RaiseToMatch(p1.Stats.Flask, guest.Stats.Flask, EntityStats.StatsTypes.Flask, pData);
            if (changed)
            {
                guest.Stats.Flask.SetToCurrentMax();
                pData.CurrentFlask = -1f;
                CoopSaveManager.SaveSlot(saveSlot);
            }
            LogInfo(
                $"[Progression] P{coopSlot + 1} stats after apply: lifeMax={guest.Stats.Life.CurrentMax:F0} " +
                $"fervourMax={guest.Stats.Fervour.CurrentMax:F0} beadSlots={guest.Stats.BeadSlots.Final:F0} " +
                $"flasks={guest.Stats.Flask.Final:F0} flaskHeal={guest.Stats.FlaskHealth.Final:F0}");
        }
        catch (Exception ex)
        {
            LogInfo($"[Progression] P{coopSlot + 1} post-apply check failed: {ex.Message}");
        }
    }

    private static bool RaiseToMatch(Framework.FrameworkCore.Attributes.Logic.Attribute host,
        Framework.FrameworkCore.Attributes.Logic.Attribute guest, EntityStats.StatsTypes type, PlayerCoopData pData)
    {
        float diff = Mathf.Floor(host.Final) - Mathf.Floor(guest.Final);
        if (diff <= 0f) return false;
        float bonus = guest.PermanetBonus + diff;
        guest.SetPermanentBonus(bonus);
        pData.PermanentBonuses[type.ToString()] = bonus;
        LogInfo($"[Progression] raised guest {type} bonus by {diff:F0} to match P1 final {host.Final:F0}.");
        return true;
    }

    private static void MergeOwnedFromVanilla(PlayerCoopData pData)
    {
        var inv = Core.InventoryManager;
        if (inv == null || pData == null) return;
        try
        {
            var prayers = inv.GetPrayersOwned();
            if (prayers != null) foreach (var pr in prayers) if (pr != null && !string.IsNullOrEmpty(pr.id)) pData.OwnedPrayers.Add(pr.id);
            var beads = inv.GetRosaryBeadOwned();
            if (beads != null) foreach (var bd in beads) if (bd != null && !string.IsNullOrEmpty(bd.id)) pData.OwnedBeads.Add(bd.id);
            var relics = inv.GetRelicsOwned();
            if (relics != null) foreach (var rl in relics) if (rl != null && !string.IsNullOrEmpty(rl.id)) pData.OwnedRelics.Add(rl.id);
            var swords = inv.GetSwordsOwned();
            if (swords != null)
            {
                foreach (var sw in swords)
                {
                    if (sw != null && !string.IsNullOrEmpty(sw.id) && !SwordElementalUpgrades.IsElementalHeart(sw.id))
                    {
                        pData.OwnedSwords.Add(sw.id.TrimStart(':'));
                    }
                }
            }
        }
        catch (Exception ex)
        {
            SwallowedExceptions.Report(ex, "Player2ProgressionSync.MergeOwnedFromVanilla");
        }
    }

    // ------------------------------------------------------------------ online network sync (host -> client)

    private static bool hasClientProgression;
    private static ProgressionSyncData lastClientProgression;
    private static int lastAppliedPenitentId;

    internal static bool ApplyingClientProgression { get; private set; }

    internal static void ResetClientState()
    {
        hasClientProgression = false;
        lastClientProgression = default(ProgressionSyncData);
        lastAppliedPenitentId = 0;
    }

    internal static ProgressionSyncData BuildForSlot(int coopSlot, Penitent p1)
    {
        PlayerCoopData pData = CoopSaveManager.CurrentSave.GetPlayer(coopSlot);
        Penitent guest = CoopPlayerRegistry.GetPenitent(coopSlot);
        Penitent statsSource = guest != null && guest.Stats != null ? guest : p1;

        var unlocked = new List<string>();
        foreach (string id in Player2SkillManager.AllIds)
        {
            if (pData.Skills.TryGetValue(id, out bool on) && on) unlocked.Add(id);
        }

        var ownedPrayers = new List<string>(pData.OwnedPrayers);
        var ownedBeads = new List<string>(pData.OwnedBeads);
        var ownedRelics = new List<string>(pData.OwnedRelics);
        var ownedSwords = new List<string>(pData.OwnedSwords);

        string[] eqBeads = new string[pData.EquippedBeads.Length];
        for (int i = 0; i < eqBeads.Length; i++) eqBeads[i] = pData.EquippedBeads[i] ?? "";

        string[] eqRelics = new string[pData.EquippedRelics.Length];
        for (int i = 0; i < eqRelics.Length; i++) eqRelics[i] = pData.EquippedRelics[i] ?? "";

        byte beadSlots = 2;
        byte maxFlasks = 2;
        if (statsSource != null && statsSource.Stats != null)
        {
            if (statsSource.Stats.BeadSlots != null)
                beadSlots = (byte)Mathf.Clamp(Mathf.RoundToInt(statsSource.Stats.BeadSlots.Final), 0, ProgressionSyncCodec.MaxEquippedBeads);
            if (statsSource.Stats.Flask != null)
                maxFlasks = (byte)Mathf.Clamp(Mathf.RoundToInt(statsSource.Stats.Flask.Final), 0, 255);
        }

        return new ProgressionSyncData
        {
            Slot = (byte)Mathf.Clamp(coopSlot, 0, CoopPlayerRegistry.MaxPlayers - 1),
            UnlockedSkills = unlocked.ToArray(),
            OwnedPrayers = ownedPrayers.ToArray(),
            EquippedPrayer = pData.EquippedPrayer ?? "",
            OwnedBeads = ownedBeads.ToArray(),
            EquippedBeads = eqBeads,
            OwnedRelics = ownedRelics.ToArray(),
            EquippedRelics = eqRelics,
            OwnedSwords = ownedSwords.ToArray(),
            EquippedSword = pData.EquippedSword ?? "",
            BeadSlots = beadSlots,
            MaxFlasks = maxFlasks,
            FlaskHealthBonus = pData.FlaskHealthBonus
        };
    }

    internal static void ReceiveClientProgression(ProgressionSyncData data)
    {
        if (!CoopNetworkManager.IsOnlineClient) return;
        if (data.Slot != CoopNetworkManager.LocalAssignedSlot) return;
        lastClientProgression = data;
        hasClientProgression = true;
        lastAppliedPenitentId = 0;
        ApplyClientProgressionToLocal(Core.Logic != null ? Core.Logic.Penitent : null);
    }

    internal static void ReapplyClientProgressionIfPending(Penitent local)
    {
        if (!CoopNetworkManager.IsOnlineClient || !hasClientProgression || local == null) return;
        if (local.GetInstanceID() == lastAppliedPenitentId) return;
        ApplyClientProgressionToLocal(local);
    }

    private static void ApplyClientProgressionToLocal(Penitent local)
    {
        if (!CoopNetworkManager.IsOnlineClient || !hasClientProgression || local == null) return;
        ProgressionSyncData data = lastClientProgression;
        ApplyingClientProgression = true;
        try
        {
            // 1. Skills (in memory only — never touch PersistentManager / CoopSaveManager).
            if (Core.SkillManager != null)
            {
                var unlockedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (data.UnlockedSkills != null)
                {
                    for (int i = 0; i < data.UnlockedSkills.Length; i++)
                    {
                        if (!string.IsNullOrEmpty(data.UnlockedSkills[i])) unlockedSet.Add(data.UnlockedSkills[i]);
                    }
                }
                foreach (string id in Player2SkillManager.AllIds)
                {
                    try
                    {
                        bool want = unlockedSet.Contains(id);
                        bool cur = Core.SkillManager.IsSkillUnlocked(id);
                        if (want && !cur) Core.SkillManager.UnlockSkill(id, ignoreChecks: true);
                        else if (!want && cur) Core.SkillManager.LockSkill(id);
                    }
                    catch (Exception ex)
                    {
                        SwallowedExceptions.Report(ex, "Player2ProgressionSync.clientSkill");
                    }
                }
            }

            // 2. Stats needed for equipped beads, flasks, and heal amount (in memory only).
            if (local.Stats != null)
            {
                if (local.Stats.BeadSlots != null)
                {
                    local.Stats.BeadSlots.SetPermanentBonus(0f);
                    float baseSlots = local.Stats.BeadSlots.Final;
                    if (data.BeadSlots > baseSlots)
                    {
                        local.Stats.BeadSlots.SetPermanentBonus(data.BeadSlots - baseSlots);
                    }
                }
                if (local.Stats.Flask != null && data.MaxFlasks > 0)
                {
                    local.Stats.Flask.SetPermanentBonus(0f);
                    local.Stats.Flask.MaxValue = data.MaxFlasks;
                }
                if (local.Stats.FlaskHealth != null)
                {
                    local.Stats.FlaskHealth.SetPermanentBonus(data.FlaskHealthBonus);
                }
            }

            // 3. Owned and equipped items (in memory only; InventoryManager postfixes are gated by ApplyingClientProgression).
            var inv = Core.InventoryManager;
            if (inv != null)
            {
                AddOwnedClientItems(data.OwnedPrayers, data.EquippedPrayer, id => inv.AddPrayer(id));
                AddOwnedClientItems(data.OwnedBeads, data.EquippedBeads, id => inv.AddRosaryBead(id));
                AddOwnedClientItems(data.OwnedRelics, data.EquippedRelics, id => inv.AddRelic(id));
                AddOwnedClientItems(data.OwnedSwords, data.EquippedSword, id => inv.AddSword(id));

                try
                {
                    if (!string.IsNullOrEmpty(data.EquippedPrayer)) inv.SetPrayerInSlot(0, data.EquippedPrayer);
                    else inv.SetPrayerInSlot(0, (Framework.Inventory.Prayer)null);
                }
                catch (Exception ex) { SwallowedExceptions.Report(ex, "Player2ProgressionSync.clientPrayer"); }

                for (int i = 0; i < ProgressionSyncCodec.MaxEquippedBeads; i++)
                {
                    try
                    {
                        string id = (data.EquippedBeads != null && i < data.EquippedBeads.Length) ? data.EquippedBeads[i] : null;
                        if (i < data.BeadSlots && !string.IsNullOrEmpty(id)) inv.SetRosaryBeadInSlot(i, id);
                        else inv.SetRosaryBeadInSlot(i, (Framework.Inventory.RosaryBead)null);
                    }
                    catch (Exception ex) { SwallowedExceptions.Report(ex, "Player2ProgressionSync.clientBead"); }
                }

                for (int i = 0; i < ProgressionSyncCodec.MaxEquippedRelics; i++)
                {
                    try
                    {
                        string id = (data.EquippedRelics != null && i < data.EquippedRelics.Length) ? data.EquippedRelics[i] : null;
                        if (!string.IsNullOrEmpty(id)) inv.SetRelicInSlot(i, id);
                        else inv.SetRelicInSlot(i, (Framework.Inventory.Relic)null);
                    }
                    catch (Exception ex) { SwallowedExceptions.Report(ex, "Player2ProgressionSync.clientRelic"); }
                }

                try
                {
                    if (!string.IsNullOrEmpty(data.EquippedSword)) inv.SetSwordInSlot(0, data.EquippedSword);
                    else inv.SetSwordInSlot(0, (Framework.Inventory.Sword)null);
                }
                catch (Exception ex) { SwallowedExceptions.Report(ex, "Player2ProgressionSync.clientSword"); }
            }

            lastAppliedPenitentId = local.GetInstanceID();
            int skillCount = data.UnlockedSkills != null ? data.UnlockedSkills.Length : 0;
            LogInfo(
                $"[Progression] client applied in-memory for P{data.Slot + 1}: skills={skillCount}/{Player2SkillManager.AllIds.Length} " +
                $"prayer={(string.IsNullOrEmpty(data.EquippedPrayer) ? "-" : data.EquippedPrayer)} beadSlots={data.BeadSlots} maxFlasks={data.MaxFlasks}");
        }
        finally
        {
            ApplyingClientProgression = false;
        }
    }

    private static void AddOwnedClientItems(string[] owned, string equippedSingle, Action<string> addFn)
    {
        if (owned != null)
        {
            for (int i = 0; i < owned.Length; i++) TryAddClientItem(owned[i], addFn);
        }
        TryAddClientItem(equippedSingle, addFn);
    }

    private static void AddOwnedClientItems(string[] owned, string[] equippedList, Action<string> addFn)
    {
        if (owned != null)
        {
            for (int i = 0; i < owned.Length; i++) TryAddClientItem(owned[i], addFn);
        }
        if (equippedList != null)
        {
            for (int i = 0; i < equippedList.Length; i++) TryAddClientItem(equippedList[i], addFn);
        }
    }

    private static void TryAddClientItem(string id, Action<string> addFn)
    {
        if (string.IsNullOrEmpty(id)) return;
        try { addFn(id); }
        catch (Exception ex) { SwallowedExceptions.Report(ex, "Player2ProgressionSync.clientAddOwned"); }
    }

    private static void LogInfo(string msg)
    {
        if (Main.CoopLocal != null)
        {
            Blasphemous.ModdingAPI.ModLog.Info(msg, Main.CoopLocal);
        }
    }
}
