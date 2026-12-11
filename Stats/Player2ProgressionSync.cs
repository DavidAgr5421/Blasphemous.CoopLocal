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

    internal static bool TakePendingFreshJoin(int coopSlot)
    {
        return pendingFreshJoin.Remove(coopSlot);
    }

    // saveSlot debe ser el mismo que usa Player2StatsSync.EnsureSynced (PersistentManager.GetAutomaticSlot()).
    // Devuelve true si el baseline de estadisticas quedo escrito y guardado en saveSlot.
    internal static bool CopyFromHost(int coopSlot, Penitent p1, int saveSlot)
    {
        if (p1 == null || coopSlot <= 0 || saveSlot < 0) return false;
        if (CoopGameConfig.Slots[coopSlot].Device != CoopDeviceType.RemoteSteam) return false;
        if (CoopSaveManager.CurrentSlot != saveSlot)
        {
            LogInfo($"[Progression] P{coopSlot + 1} not copied: active save slot {CoopSaveManager.CurrentSlot} differs from {saveSlot}.");
            return false;
        }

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
            Player2InventoryManager.SyncAllVanillaInventoryToCoopPlayers();

            // Re-resolve after the inventory sync: every write below must land in the live object that
            // Player2StatsSync.EnsureSynced reads (GetSlotData(saveSlot).GetPlayer(coopSlot)), even if the slot data
            // was reloaded from disk in between.
            pData = CoopSaveManager.GetSlotData(saveSlot).GetPlayer(coopSlot);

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

    private static void LogInfo(string msg)
    {
        if (Main.CoopLocal != null)
        {
            Blasphemous.ModdingAPI.ModLog.Info(msg, Main.CoopLocal);
        }
    }
}
