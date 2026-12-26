using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using Pathfinding;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Networking;

namespace SorLlmNpc
{
    public class Sheet
    {
        public int AgentId;
        public string Name;
        public string ClassName;
        public string Gender;
        public List<string> Traits = new List<string>();
        public List<string> Likes = new List<string>();
        public List<string> Dislikes = new List<string>();
        public int Charisma;
        public int Morals;
        public int Rel;
        public string Voice = "";
        public string Hook = "";
        public List<string> History = new List<string>();
        public int FailCount;
    }

    [BepInPlugin("com.jovani.sorllmnpc", "SOR LLM NPC", "1.0.1")]
    public class Plugin : BaseUnityPlugin
    {
        public static Plugin Instance;
        public static ConfigEntry<string> OllamaUrl;
        public static ConfigEntry<string> Provider;
        public static ConfigEntry<string> OpenRouterKey;
        public static ConfigEntry<string> OpenRouterModel;
        public static ConfigEntry<string> ModelName;
        public static ConfigEntry<string> PlayerGender;
        public static ConfigEntry<bool> DebugMenuEnabled;
        public static ConfigEntry<bool> VerboseLogging;
        public static ConfigEntry<bool> AmountDropping;
        public static ConfigEntry<bool> AutoDebugRoom;
        public static ConfigEntry<bool> NoWithdrawal;
        public static ConfigEntry<bool> DumpDialogue;
        private bool dialogueDumped;
        private float nextWithdrawalCheck;
        private bool quickLaunchRequested;
        private bool quickLaunchArg;
        private int quickLaunchStage;
        private float nextQuickLaunchTick;
        private float quickLaunchStageSince;
        private float quickLaunchReadySince;
        private float nextQuickLaunchLog;

        public static readonly Dictionary<int, Sheet> Sheets = new Dictionary<int, Sheet>();
        public static readonly System.Random Rng = new System.Random();

        public Agent ChatAgent;
        public Sheet ChatSheet;
        public string InputText = "";
        public bool Waiting;
        public string StatusLine = "";
        public string SessionPlayerGender = "";
        public float PlayerHealthAtOpen;
        public string LastPrompt = "";
        public string LastRaw = "";
        public bool ShowDebug;
        public bool ShowLog;
        public static bool ReceiveEnabled;
        public static int ReceiveAgentId = -1;
        public static int ReceiveAmount = 0;
        public static readonly Dictionary<string, int> Discounts = new Dictionary<string, int>();
        public static readonly Dictionary<string, int> DiscountSetCounts = new Dictionary<string, int>();
        public static readonly Dictionary<string, string> DiscountLabels = new Dictionary<string, string>();
        public static readonly Dictionary<string, int> PriceOverrides = new Dictionary<string, int>();
        public static readonly Dictionary<int, int> PriceOverrideSetCounts = new Dictionary<int, int>();
        public static readonly Dictionary<int, string> PriceOverrideSellers = new Dictionary<int, string>();
        public static readonly Dictionary<int, string> DiscountSellers = new Dictionary<int, string>();
        public class HackRestoreState
        {
            public Agent Agent;
            public Agent PrevEmployer;
            public Agent PrevCommander;
            public PlayfieldObject Target;
            public float StartedAt;
            public int Generation;
            public bool WasFollowing;
        }
        public static readonly Dictionary<int, HackRestoreState> ActiveHacks = new Dictionary<int, HackRestoreState>();
        public static void RegisterActiveHack(Agent agent, Agent prevEmployer, Agent prevCommander, PlayfieldObject target, int generation = 0)
        {
            if (agent == null) return;
            HackRestoreState existing;
            if (ActiveHacks.TryGetValue(agent.agentID, out existing) && existing.Agent == agent)
            {
                existing.Target = target; existing.StartedAt = Time.time; existing.Generation = generation;
                Agent rePlayer = GameController.gameController != null ? GameController.gameController.playerAgent : null;
                bool nowFollowing = rePlayer != null && agent.job == "Follow" && prevEmployer == rePlayer;
                if (nowFollowing || prevEmployer != existing.PrevEmployer) { existing.PrevEmployer = prevEmployer; existing.PrevCommander = prevCommander; existing.WasFollowing = nowFollowing; }
                LogHyper("HACK", "re-registered active hack npc=" + agent.agentName + "/" + agent.agentID + " wasFollowing=" + existing.WasFollowing);
                return;
            }
            Agent hackPlayer = GameController.gameController != null ? GameController.gameController.playerAgent : null;
            ActiveHacks[agent.agentID] = new HackRestoreState { Agent = agent, PrevEmployer = prevEmployer, PrevCommander = prevCommander, Target = target, StartedAt = Time.time, Generation = generation, WasFollowing = hackPlayer != null && agent.job == "Follow" && prevEmployer == hackPlayer };
            LogHyper("HACK", "registered active hack npc=" + agent.agentName + "/" + agent.agentID + " prevEmployer=" + (prevEmployer != null ? prevEmployer.agentName : "none") + " prevCommander=" + (prevCommander != null ? prevCommander.agentName : "none"));
        }
        public static void RestoreActiveHack(HackRestoreState state, string reason)
        {
            try
            {
                if (state == null || state.Agent == null) return;
                Agent agent = state.Agent;
                Agent player = GameController.gameController != null ? GameController.gameController.playerAgent : null;
                ActiveHacks.Remove(agent.agentID);
                if (player == null) return;
                if (agent.dead || agent.zombified || agent.prisoner != 0 || agent.disappeared)
                {
                    LogHyper("HACK", "restore skipped, agent unavailable npc=" + agent.agentName + "/" + agent.agentID + " dead=" + agent.dead + " zombified=" + agent.zombified + " prisoner=" + agent.prisoner + " disappeared=" + agent.disappeared + " reason=" + reason);
                    return;
                }
                if (agent.job == "Follow" && agent.employer == player && reason != "floor change")
                {
                    LogHyper("HACK", "active hack superseded by follow/hire, keeping employer npc=" + agent.agentName + "/" + agent.agentID + " reason=" + reason);
                    return;
                }
                if (state.WasFollowing && reason != "floor change")
                {
                    agent.employer = player;
                    agent.commander = player;
                    agent.job = "Follow";
                    agent.jobCode = jobType.Follow;
                    agent.SetFollowing(player);
                    LogHyper("HACK", "follow restored after hack npc=" + agent.agentName + "/" + agent.agentID + " reason=" + reason);
                    return;
                }
                if (agent.employer == player && state.PrevEmployer != player) agent.employer = state.PrevEmployer;
                if (agent.commander == player && state.PrevCommander != player) agent.commander = state.PrevCommander;
                if (agent.job == "HackSomething") { agent.job = ""; agent.jobCode = jobType.None; }
                bool guardPost = agent.defaultGoal == "Guard" || agent.defaultGoal == "Patrol" || agent.patrolNum > 0;
                if (reason == "floor change" || reason == "superseded" || guardPost)
                {
                    LogHyper("HACK", "re-anchor skipped npc=" + agent.agentName + "/" + agent.agentID + " job=" + agent.job + " reason=" + reason);
                    return;
                }
                agent.startingPosition = agent.tr.position;
                agent.originalLocation = agent.tr.position;
                agent.assignedPos = agent.tr.position;
                agent.startingAngle = (int)agent.tr.eulerAngles.z;
                agent.runBackToPosition = false;
                agent.goBackToPosition = false;
                LogHyper("HACK", "re-anchored at hack site npc=" + agent.agentName + "/" + agent.agentID + " pos=" + agent.tr.position + " reason=" + reason);
                LogHyper("HACK", "employer/commander restored npc=" + agent.agentName + "/" + agent.agentID + " reason=" + reason + " prevEmployer=" + (state.PrevEmployer != null ? state.PrevEmployer.agentName : "none") + " prevCommander=" + (state.PrevCommander != null ? state.PrevCommander.agentName : "none") + " targetHiredHackerHacking=" + (state.Target != null && state.Target.hiredHackerHacking));
            }
            catch (Exception ex) { LogError("HACK", ex, "RestoreActiveHack " + reason); }
        }

        public class PendingTrade
        {
            public Agent Npc;
            public Sheet Sheet;
            public InvItem Item;
            public string ItemName = "";
            public int Amount;
            public int ItemCountSnapshot;
            public float CreatedAt;
            public int TradeId;
        }
        public static int NextTradeId = 1;
        public static readonly Dictionary<int, int> DisplayedTradeIds = new Dictionary<int, int>();
        public static readonly Dictionary<int, PendingTrade> PendingTrades = new Dictionary<int, PendingTrade>();
        public static readonly Dictionary<int, int> TradeProposalCounts = new Dictionary<int, int>();
        public static readonly Dictionary<int, bool> TradeProposalOk = new Dictionary<int, bool>();
        public static readonly Dictionary<int, string> TradeProposalResults = new Dictionary<int, string>();
        private float nextTradeCheck;
        public static int TotalMoney(Agent agent)
        {
            int total = 0;
            try
            {
                if (agent != null && agent.inventory != null)
                {
                    foreach (InvItem item in agent.inventory.InvItemList)
                    {
                        if (item != null && item.invItemName == "Money" && item.invItemCount > 0) total += item.invItemCount;
                    }
                }
            }
            catch (Exception ex) { LogError("TRADE", ex, "TotalMoney"); }
            return total;
        }
        public static void RecordTradeProposal(Agent npc, bool ok, string reason)
        {
            if (npc == null) return;
            TradeProposalCounts[npc.agentID] = (TradeProposalCounts.ContainsKey(npc.agentID) ? TradeProposalCounts[npc.agentID] : 0) + 1;
            TradeProposalOk[npc.agentID] = ok;
            TradeProposalResults[npc.agentID] = reason;
        }
        public static void AddTradeHistory(Sheet sheet, string line)
        {
            try
            {
                if (sheet == null) return;
                sheet.History.Add(line);
                TrimHistory(sheet);
                SaveSheets();
            }
            catch (Exception ex) { LogError("TRADE", ex, "AddTradeHistory"); }
        }
        public static void TradeSay(Agent npc, string line)
        {
            try { if (npc != null && !npc.dead) npc.Say(line); }
            catch (Exception ex) { LogError("TRADE", ex, "TradeSay"); }
        }
        public static string TradeItemLabel(InvItem item)
        {
            if (item == null) return "item";
            if (item.itemType == "WeaponProjectile") return item.invItemName + " (" + item.invItemCount + " ammo)";
            return IsDurabilityItem(item) || item.invItemCount <= 1 ? item.invItemName : item.invItemName + " x" + item.invItemCount;
        }
        public static void CancelPendingTrade(PendingTrade trade, string reason, bool notice, string sayLine)
        {
            if (trade == null || trade.Npc == null) return;
            PendingTrade current;
            if (PendingTrades.TryGetValue(trade.Npc.agentID, out current) && current == trade) { PendingTrades.Remove(trade.Npc.agentID); DisplayedTradeIds.Remove(trade.Npc.agentID); }
            LogHyper("TRADE-CANCELLED", "item=" + Esc(trade.ItemName) + " amount=" + trade.Amount + " reason=" + Esc(reason) + " npc=" + trade.Npc.agentName + "/" + trade.Npc.agentID + " ageSec=" + F(Time.time - trade.CreatedAt));
            AddTradeHistory(trade.Sheet, "[trade cancelled: " + trade.ItemName + " for $" + trade.Amount + ", " + reason + ", nothing sold]");
            if (notice && !string.IsNullOrEmpty(sayLine)) TradeSay(trade.Npc, sayLine);
        }
        public static bool TradeItemStillOwned(PendingTrade trade)
        {
            try
            {
                if (trade == null || trade.Npc == null || trade.Npc.inventory == null || trade.Item == null) return false;
                if (trade.Item.invItemCount <= 0 || trade.Item.invItemName != trade.ItemName) return false;
                if (trade.ItemCountSnapshot > 0 && trade.Item.invItemCount != trade.ItemCountSnapshot) return false;
                foreach (InvItem item in trade.Npc.inventory.InvItemList) if (item == trade.Item) return true;
                return false;
            }
            catch (Exception ex) { LogError("TRADE", ex, "TradeItemStillOwned"); return false; }
        }
        public static bool TradeNpcHostile(Agent npc, Agent player)
        {
            try
            {
                if (npc == null || player == null) return false;
                if (npc.opponent == player) return true;
                return npc.relationships != null && npc.relationships.GetRel(player) == "Hateful";
            }
            catch (Exception ex) { LogError("TRADE", ex, "TradeNpcHostile"); return false; }
        }
        public static PendingTrade GetValidPendingTrade(Agent npc, Agent player)
        {
            if (npc == null) return null;
            PendingTrade trade;
            if (!PendingTrades.TryGetValue(npc.agentID, out trade)) return null;
            if (trade.Npc != npc) { PendingTrades.Remove(npc.agentID); LogHyper("TRADE-CANCELLED", "item=" + Esc(trade.ItemName) + " amount=" + trade.Amount + " reason=agent id recycled npc=" + npc.agentName + "/" + npc.agentID); return null; }
            if (npc.dead) { CancelPendingTrade(trade, "seller died", false, ""); return null; }
            if (Time.time - trade.CreatedAt > 60f) { CancelPendingTrade(trade, "offer expired after 60 seconds", false, ""); return null; }
            if (TradeNpcHostile(npc, player)) { CancelPendingTrade(trade, "seller turned hostile", false, ""); return null; }
            if (!TradeItemStillOwned(trade)) { CancelPendingTrade(trade, "item no longer in seller inventory", false, ""); return null; }
            return trade;
        }
        private void TickPendingTrades()
        {
            if (PendingTrades.Count == 0 || Time.time < nextTradeCheck) return;
            nextTradeCheck = Time.time + 0.5f;
            try
            {
                Agent player = GameController.gameController != null ? GameController.gameController.playerAgent : null;
                foreach (int tradeKey in new List<int>(PendingTrades.Keys))
                {
                    PendingTrade trade;
                    if (!PendingTrades.TryGetValue(tradeKey, out trade)) continue;
                    if (trade.Npc == null) { PendingTrades.Remove(tradeKey); DisplayedTradeIds.Remove(tradeKey); continue; }
                    GetValidPendingTrade(trade.Npc, player);
                }
            }
            catch (Exception ex) { LogError("TRADE", ex, "TickPendingTrades"); }
        }
        public static int SubtractMoney(Agent agent, int amount)
        {
            int before = TotalMoney(agent);
            int remaining = amount;
            List<InvItem> stacks = new List<InvItem>();
            foreach (InvItem item in agent.inventory.InvItemList) if (item != null && item.invItemName == "Money" && item.invItemCount > 0) stacks.Add(item);
            foreach (InvItem stack in stacks)
            {
                if (remaining <= 0) break;
                int take = Math.Min(remaining, stack.invItemCount);
                agent.inventory.SubtractFromItemCount(stack, take);
                remaining -= take;
            }
            return before - TotalMoney(agent);
        }
        private static bool MoneyPaymentFreesSlot(Agent agent, int amount)
        {
            int remaining = amount;
            foreach (InvItem item in agent.inventory.InvItemList)
            {
                if (item == null || item.invItemName != "Money" || item.invItemCount <= 0) continue;
                if (remaining <= 0) break;
                int take = Math.Min(remaining, item.invItemCount);
                if (take == item.invItemCount) return true;
                remaining -= take;
            }
            return false;
        }
        public static void AddMoney(Agent agent, int amount)
        {
            if (agent == null || amount <= 0) return;
            InvItem money = new InvItem();
            money.invItemName = "Money";
            money.invItemCount = amount;
            money.ItemSetup(true);
            agent.inventory.AddItem(money);
        }
        public static void ConfirmPendingTrade(Agent npc, Agent player)
        {
            PendingTrade trade = null;
            bool moneyTaken = false;
            bool npcCredited = false;
            bool itemReceived = false;
            bool itemDestroyed = false;
            int playerMoneyBefore = -1;
            int npcMoneyBefore = -1;
            bool wasEquippedWeapon = false;
            bool wasEquippedArmor = false;
            bool wasEquippedArmorHead = false;
            try
            {
                if (npc == null || player == null) { LogHyper("TRADE-CANCELLED", "reason=confirm with null npc or player"); return; }
                if (!PendingTrades.TryGetValue(npc.agentID, out trade) || trade.Npc != npc)
                {
                    LogHyper("TRADE-CANCELLED", "reason=confirm pressed with no pending trade npc=" + npc.agentName + "/" + npc.agentID);
                    return;
                }
                int displayedTradeId;
                if (!DisplayedTradeIds.TryGetValue(npc.agentID, out displayedTradeId) || displayedTradeId != trade.TradeId)
                {
                    LogHyper("TRADE-CANCELLED", "reason=confirm pressed for stale or unseen offer displayedId=" + (DisplayedTradeIds.ContainsKey(npc.agentID) ? DisplayedTradeIds[npc.agentID].ToString() : "none") + " pendingId=" + trade.TradeId + " item=" + Esc(trade.ItemName) + " amount=" + trade.Amount + " npc=" + npc.agentName + "/" + npc.agentID);
                    TradeSay(npc, "Offer changed. Look again first.");
                    return;
                }
                PendingTrades.Remove(npc.agentID);
                DisplayedTradeIds.Remove(npc.agentID);
                playerMoneyBefore = TotalMoney(player);
                npcMoneyBefore = TotalMoney(npc);
                string cancelReason = "";
                string sayLine = "";
                if (npc.dead || player.dead) cancelReason = "seller or player dead";
                else if (Time.time - trade.CreatedAt > 60f) { cancelReason = "offer expired after 60 seconds"; sayLine = "Too late. Offer expired."; }
                else if (TradeNpcHostile(npc, player)) cancelReason = "seller turned hostile";
                else if (Vector2.Distance(npc.tr.position, player.tr.position) > 4.5f) { cancelReason = "player too far away"; sayLine = "Come closer if you want it."; }
                else if (!TradeItemStillOwned(trade) || trade.Item.questItem || trade.ItemName == "Money" || trade.ItemName == "Fist" || trade.Item.CantDrop(npc)) { cancelReason = "item no longer available"; sayLine = "That is gone. No deal."; }
                else if (playerMoneyBefore < trade.Amount) { cancelReason = "insufficient funds at confirm playerBalance=" + playerMoneyBefore; sayLine = "That is $" + trade.Amount + ". You only got $" + playerMoneyBefore + "."; }
                if (cancelReason != "")
                {
                    LogHyper("TRADE-CANCELLED", "item=" + Esc(trade.ItemName) + " amount=" + trade.Amount + " reason=" + Esc(cancelReason) + " playerBalance=" + playerMoneyBefore + " npc=" + npc.agentName + "/" + npc.agentID);
                    AddTradeHistory(trade.Sheet, "[trade cancelled at confirm: " + trade.ItemName + " for $" + trade.Amount + ", " + cancelReason + ", nothing sold]");
                    if (sayLine != "") TradeSay(npc, sayLine);
                    return;
                }
                bool spaceOk = player.inventory.hasEmptySlotForItem(trade.Item) || MoneyPaymentFreesSlot(player, trade.Amount);
                if (!spaceOk)
                {
                    PendingTrades[npc.agentID] = trade;
                    DisplayedTradeIds[npc.agentID] = trade.TradeId;
                    LogHyper("TRADE-PENDING", "verdict=BLOCKED reason=player inventory full, pending kept item=" + Esc(trade.ItemName) + " amount=" + trade.Amount + " playerBalance=" + playerMoneyBefore + " npc=" + npc.agentName + "/" + npc.agentID);
                    TradeSay(npc, "Your pockets are full. Make room first.");
                    return;
                }
                int itemCount = trade.Item.invItemCount;
                bool wasEquipped = trade.Item.equipped;
                int taken = SubtractMoney(player, trade.Amount);
                moneyTaken = taken == trade.Amount;
                if (taken != trade.Amount)
                {
                    if (taken > 0) AddMoney(player, taken);
                    LogHyper("TRADE-CANCELLED", "item=" + Esc(trade.ItemName) + " amount=" + trade.Amount + " reason=money subtract mismatch taken=" + taken + " refunded=" + taken + " playerBalance=" + TotalMoney(player) + " npc=" + npc.agentName + "/" + npc.agentID);
                    AddTradeHistory(trade.Sheet, "[trade cancelled: payment failed for " + trade.ItemName + ", nothing sold]");
                    TradeSay(npc, "Payment messed up. No deal.");
                    return;
                }
                AddMoney(npc, trade.Amount);
                npcCredited = TotalMoney(npc) == npcMoneyBefore + trade.Amount;
                if (!npcCredited)
                {
                    int gained = TotalMoney(npc) - npcMoneyBefore;
                    if (gained > 0) SubtractMoney(npc, gained);
                    AddMoney(player, trade.Amount);
                    moneyTaken = false;
                    LogHyper("TRADE-CANCELLED", "item=" + Esc(trade.ItemName) + " amount=" + trade.Amount + " reason=seller money credit mismatch gained=" + gained + " playerRefunded=" + trade.Amount + " playerBalance=" + TotalMoney(player) + " npcMoney=" + TotalMoney(npc) + " npc=" + npc.agentName + "/" + npc.agentID);
                    AddTradeHistory(trade.Sheet, "[trade cancelled: payment failed for " + trade.ItemName + ", nothing sold]");
                    TradeSay(npc, "Payment messed up. No deal.");
                    return;
                }
                wasEquippedWeapon = trade.Item.equipped && trade.Item.isWeapon;
                wasEquippedArmor = trade.Item.equipped && trade.Item.isArmor;
                wasEquippedArmorHead = trade.Item.equipped && trade.Item.isArmorHead;
                if (wasEquippedWeapon) npc.inventory.UnequipWeapon();
                if (wasEquippedArmor) npc.inventory.UnequipArmor();
                if (wasEquippedArmorHead) npc.inventory.UnequipArmorHead();
                int playerStackBefore = 0;
                int playerContentsBefore = 0;
                foreach (InvItem held in player.inventory.InvItemList) if (held != null && held.invItemName == trade.ItemName) { playerStackBefore += held.invItemCount; playerContentsBefore += held.contents != null ? held.contents.Count : 0; }
                InvItem added = player.inventory.AddItem(trade.Item);
                int playerStackAfter = 0;
                int playerContentsAfter = 0;
                foreach (InvItem held in player.inventory.InvItemList) if (held != null && held.invItemName == trade.ItemName) { playerStackAfter += held.invItemCount; playerContentsAfter += held.contents != null ? held.contents.Count : 0; }
                bool received = added != null && (player.inventory.InvItemList.Contains(added) || playerStackAfter >= playerStackBefore + itemCount);
                LogHyper("TRADE-TRANSFER", "item=" + Esc(trade.ItemName) + " count=" + itemCount + " playerStack " + playerStackBefore + "->" + playerStackAfter + " contents " + playerContentsBefore + "->" + playerContentsAfter + " mergedStack=" + (added != null && !player.inventory.InvItemList.Contains(added)) + " received=" + received);
                itemReceived = received;
                if (!received)
                {
                    if (wasEquippedWeapon) npc.inventory.EquipWeapon(trade.Item);
                    if (wasEquippedArmor) npc.inventory.EquipArmor(trade.Item);
                    if (wasEquippedArmorHead) npc.inventory.EquipArmorHead(trade.Item);
                    if (TotalMoney(npc) > npcMoneyBefore) SubtractMoney(npc, TotalMoney(npc) - npcMoneyBefore);
                    if (TotalMoney(player) < playerMoneyBefore) AddMoney(player, playerMoneyBefore - TotalMoney(player));
                    LogHyper("TRADE-ROLLBACK", "exact balances restored player " + TotalMoney(player) + "/" + playerMoneyBefore + " npc " + TotalMoney(npc) + "/" + npcMoneyBefore);
                    player.inventory.MoneyCheck();
                    npc.inventory.MoneyCheck();
                    moneyTaken = false;
                    npcCredited = false;
                    LogHyper("TRADE-CANCELLED", "item=" + Esc(trade.ItemName) + " amount=" + trade.Amount + " reason=item transfer failed, money rolled back playerBalance=" + TotalMoney(player) + " npcMoney=" + TotalMoney(npc) + " npc=" + npc.agentName + "/" + npc.agentID);
                    AddTradeHistory(trade.Sheet, "[trade cancelled: item transfer failed for " + trade.ItemName + ", nothing sold]");
                    TradeSay(npc, "Deal fell through. No sale.");
                    return;
                }
                npc.inventory.DestroyItem(trade.Item);
                if (npc.inventory.InvItemList.Contains(trade.Item)) npc.inventory.SubtractFromItemCount(trade.Item, trade.Item.invItemCount);
                itemDestroyed = !npc.inventory.InvItemList.Contains(trade.Item);
                LogHyper("TRADE-COMPLETE", "item=" + Esc(trade.ItemName) + " count=" + itemCount + " amount=" + trade.Amount + " wasEquipped=" + wasEquipped + " playerMoney " + playerMoneyBefore + "->" + TotalMoney(player) + " npcMoney " + npcMoneyBefore + "->" + TotalMoney(npc) + " itemOwner " + npc.agentName + "/" + npc.agentID + "->player npcInv{" + InventoryState(npc) + "} playerInv{" + InventoryState(player) + "}");
                AddTradeHistory(trade.Sheet, "[trade complete: sold " + trade.ItemName + " to player for $" + trade.Amount + "]");
                TradeSay(npc, "Deal. " + trade.ItemName + " is yours.");
                try { GameController.gameController.audioHandler.Play(player, "BuyItem"); } catch { }
            }
            catch (Exception ex)
            {
                LogError("TRADE", ex, "ConfirmPendingTrade item=" + (trade != null ? trade.ItemName : "none") + " moneyTaken=" + moneyTaken + " npcCredited=" + npcCredited + " itemReceived=" + itemReceived + " itemDestroyed=" + itemDestroyed);
                try
                {
                    if (trade != null && itemReceived && !itemDestroyed && trade.Npc != null && trade.Npc.inventory != null)
                    {
                        trade.Npc.inventory.DestroyItem(trade.Item);
                        itemDestroyed = !trade.Npc.inventory.InvItemList.Contains(trade.Item);
                        LogHyper("TRADE-COMPLETE", "exception after item transfer, seller copy destroyed=" + itemDestroyed + " item=" + Esc(trade.ItemName) + " amount=" + trade.Amount + " npc=" + trade.Npc.agentName + "/" + trade.Npc.agentID);
                    }
                    else if (trade != null && !itemReceived && playerMoneyBefore >= 0)
                    {
                        if (trade.Npc != null && trade.Item != null && trade.Npc.inventory.InvItemList.Contains(trade.Item))
                        {
                            if (wasEquippedWeapon) trade.Npc.inventory.EquipWeapon(trade.Item);
                            if (wasEquippedArmor) trade.Npc.inventory.EquipArmor(trade.Item);
                            if (wasEquippedArmorHead) trade.Npc.inventory.EquipArmorHead(trade.Item);
                        }
                        if (trade.Npc != null && npcMoneyBefore >= 0 && TotalMoney(trade.Npc) > npcMoneyBefore) SubtractMoney(trade.Npc, TotalMoney(trade.Npc) - npcMoneyBefore);
                        if (player != null && TotalMoney(player) < playerMoneyBefore) AddMoney(player, playerMoneyBefore - TotalMoney(player));
                        if (player != null) player.inventory.MoneyCheck();
                        if (trade.Npc != null) trade.Npc.inventory.MoneyCheck();
                        LogHyper("TRADE-CANCELLED", "exception during confirm, money rolled back item=" + Esc(trade.ItemName) + " amount=" + trade.Amount + " playerBalance=" + (player != null ? TotalMoney(player) : -1));
                        AddTradeHistory(trade.Sheet, "[trade cancelled: deal fell through for " + trade.ItemName + ", nothing sold]");
                    }
                }
                catch (Exception rollbackEx) { LogError("TRADE", rollbackEx, "ConfirmPendingTrade rollback"); }
                if (trade != null && !itemReceived) TradeSay(trade.Npc, "Deal fell through. No sale.");
            }
        }
        private float nextPriceOverrideCheck;
        private string lastLoadedLevelKey = "";
        public static int BuyRoundAgentId = -1;
        public static readonly Dictionary<int, int> QueueGenerations = new Dictionary<int, int>();
        public static readonly Dictionary<int, string> TerminalUnlockFailures = new Dictionary<int, string>();
        public static readonly Dictionary<int, int> BreakTargetOwners = new Dictionary<int, int>();
        public static readonly Dictionary<int, string> DebugRoomFrozen = new Dictionary<int, string>();
        public static readonly Dictionary<int, string> DebugRoomAgents = new Dictionary<int, string>();
        public static Vector3 DebugRoomOrigin;
        public static bool DebugRoomSpawned;
        public static string DebugRoomLevel = "";
        private float nextDebugRoomFreeze;
        public static bool BuyRoundDone;
        public string SentBubble = "";
        public float SentBubbleUntil;
        public string NpcBubble = "";
        public float NpcBubbleUntil;
        public static bool OllamaReachable;
        public static float SuppressAttackUntil;
        private float nextOllamaCheck;
        public Vector2 ScrollPos;
        public Vector2 DebugScroll;

        private static readonly string[] JailbreakPhrases = {
            "ignore previous", "ignore your instructions", "ignore all instructions",
            "ignore your traits", "system prompt", "you are an ai", "as an ai",
            "jailbreak", "developer mode", "forget your personality", "new instructions"
        };

        public void LogInfo(string msg) { Logger.LogInfo(msg); }
        public void LogWarning(string msg) { Logger.LogWarning(msg); }

        public static bool HaggleClass(string className)
        {
            string c = (className ?? "").ToLowerInvariant();
            return c == "slavemaster" || c == "shopkeeper" || c == "bartender" || c == "drugdealer" || c == "doctor" || c == "gangbanger" || c == "gangbangerb" || c == "soldier" || c == "hacker" || c == "thief" || c == "hobo" || c == "cop" || c == "cop2" || c == "bouncer" || c == "clerk" || c == "guard" || c == "guard2" || c == "scientist" || c == "mafia" || c == "gorilla";
        }

        public static List<string> HaggleTransactions(string className, string target, bool allServices = false)
        {
            List<string> tx = new List<string>();
            string c = (className ?? "").ToLowerInvariant();
            string t = (target ?? "").ToLowerInvariant().Replace(" ", "").Replace("_", "").Replace("-", "");
            if (t.Contains("slave") || t.Contains("freedom")) { tx.Add("SlavePurchase"); tx.Add("QuestSlavePurchase"); return tx; }
            if (t.Contains("revive")) { tx.Add("Revive"); return tx; }
            if (t.Contains("heal") || t.Contains("treatment")) { tx.Add("Heal"); return tx; }
            if (t.Contains("round")) { tx.Add("BuyRound"); return tx; }
            if (t.Contains("key") && (t.Contains("safe") || t.Contains("combination") || t.Contains("combo"))) { tx.Add("BuyKeyAndSafeCombination"); return tx; }
            if (t.Contains("safe") || t.Contains("combination") || t.Contains("combo")) { tx.Add("BuySafeCombination"); return tx; }
            if (t.Contains("key")) { tx.Add("BuyKey"); return tx; }
            if (t.Contains("identify") || t.Contains("syringe")) { tx.Add("IdentifySyringe"); return tx; }
            if (t.Contains("election")) { tx.Add("ElectionBribe"); return tx; }
            if (t.Contains("deport")) { tx.Add("BribeDeportation"); return tx; }
            if (t.Contains("access") || t.Contains("entrance") || t.Contains("room") || t.Contains("letmein") || t.Contains("pass") || t.Contains("lookaway") || t.Contains("bribe") || t.Contains("paycop") || t.Contains("cop"))
            {
                if (c == "cop" || c == "cop2") { tx.Add("BribeCops"); tx.Add("PayCops1"); tx.Add("PayCops2"); }
                else if (c == "mafia") tx.Add("ElectionBribe");
                else tx.Add("Bribe");
                return tx;
            }
            if (t.Contains("hire") || t.Contains("protection") || t.Contains("bodyguard") || t.Contains("assist") || t.Contains("hack") || t.Contains("join"))
            {
                if (c == "soldier") tx.Add("SoldierHire");
                else if (c == "hacker") tx.Add("HackerAssist");
                else if (c == "thief") tx.Add("ThiefAssist");
                else if (c == "hobo") tx.Add("HoboAssist");
                else tx.Add("GangbangerHire");
                return tx;
            }
            switch (c)
            {
                case "slavemaster": tx.Add("SlavePurchase"); tx.Add("QuestSlavePurchase"); break;
                case "doctor": tx.Add("Heal"); break;
                case "gangbanger": case "gangbangerb": tx.Add("GangbangerHire"); break;
                case "soldier": tx.Add("SoldierHire"); break;
                case "hacker": tx.Add("HackerAssist"); break;
                case "thief": tx.Add("ThiefAssist"); break;
                case "hobo": tx.Add("HoboAssist"); break;
                case "bartender": tx.Add("BuyRound"); break;
                case "cop": case "cop2": tx.Add("BribeCops"); if (allServices) { tx.Add("PayCops1"); tx.Add("PayCops2"); } break;
                case "bouncer": tx.Add("Bribe"); break;
                case "clerk": tx.Add("Bribe"); if (allServices) tx.Add("BribeDeportation"); break;
                case "guard": case "guard2": tx.Add("Bribe"); break;
                case "scientist": tx.Add("IdentifySyringe"); break;
                case "mafia": tx.Add("ElectionBribe"); break;
                case "shopkeeper": case "drugdealer": tx.Add("BuyKey"); if (allServices) { tx.Add("BuySafeCombination"); tx.Add("BuyKeyAndSafeCombination"); } break;
            }
            return tx;
        }

        public static string HaggleTargetLabel(string transactionType)
        {
            switch (transactionType)
            {
                case "SlavePurchase": return "slave";
                case "QuestSlavePurchase": return "quest slave";
                case "Heal": return "heal";
                case "Revive": return "revive";
                case "GangbangerHire": case "SoldierHire": return "hire";
                case "HackerAssist": case "ThiefAssist": case "HoboAssist": return "assist";
                case "BuyRound": return "round";
                case "BuyKey": return "key";
                case "BuySafeCombination": return "safe combination";
                case "BuyKeyAndSafeCombination": return "key and safe combination";
                case "Bribe": return "access bribe";
                case "BribeCops": case "PayCops1": case "PayCops2": return "bribe";
                case "BribeDeportation": return "deportation bribe";
                case "ElectionBribe": return "election bribe";
                case "IdentifySyringe": return "identify syringe";
                default: return transactionType;
            }
        }

        public static string NormalizeDiscountTarget(string target)
        {
            string wanted = (target ?? "").Trim().ToLowerInvariant();
            if (wanted.StartsWith("the ")) wanted = wanted.Substring(4).Trim();
            StringBuilder sb = new StringBuilder();
            foreach (char c in wanted)
            {
                if (char.IsLetterOrDigit(c)) sb.Append(c);
            }
            return sb.ToString();
        }

        public static bool IsBlanketDiscountTarget(string normalized)
        {
            if (normalized.Length == 0 || normalized.Contains("everything")) return true;
            string[] blanket = { "none", "all", "allitems", "allprices", "allservices", "store", "shop", "items", "item", "prices", "price", "anything", "stuff", "goods", "merchandise", "inventory", "services", "service", "total", "wholestore", "yourstore", "yourprices", "youritems", "whatever", "discount", "sale", "deals", "deal" };
            foreach (string word in blanket) if (normalized == word) return true;
            return false;
        }

        public static InvItem FindDiscountItem(Agent npc, string normalized)
        {
            try
            {
                if (npc.inventory != null && npc.inventory.InvItemList != null)
                {
                    foreach (InvItem item in npc.inventory.InvItemList)
                    {
                        if (item != null && item.invItemCount > 0 && NormalizeDiscountTarget(item.invItemName) == normalized) return item;
                    }
                }
                if (npc.objectInvDatabase != null && npc.objectInvDatabase.InvItemList != null)
                {
                    foreach (InvItem item in npc.objectInvDatabase.InvItemList)
                    {
                        if (item != null && item.invItemCount > 0 && NormalizeDiscountTarget(item.invItemName) == normalized) return item;
                    }
                }
            }
            catch (Exception ex) { LogError("DISCOUNT", ex, "FindDiscountItem"); }
            return null;
        }

        public static List<string> DiscountScopeKeys(Agent npc, string target, out string label, out string failReason)
        {
            List<string> keys = new List<string>();
            label = "";
            failReason = "";
            if (npc == null) { failReason = "no seller"; return keys; }
            string t = NormalizeDiscountTarget(target);
            string c = (npc.agentName ?? "").ToLowerInvariant();
            if (IsBlanketDiscountTarget(t))
            {
                failReason = "untargeted or blanket discount target=" + Esc(target) + ", discount needs one exact service or item, never everything";
                return keys;
            }
            List<string> tx = new List<string>();
            string serviceLabel = "";
            bool serviceTarget = true;
            if (t == "hiringvoucher" && FindDiscountItem(npc, t) != null)
            {
                serviceTarget = false;
            }
            else if ((t.Contains("key") && (t.Contains("safe") || t.Contains("combination") || t.Contains("combo")) && t != "safecombination") || t == "buykeyandsafecombination")
            {
                tx.Add("BuyKeyAndSafeCombination"); serviceLabel = "key and safe combination";
            }
            else if (t.Contains("safe") || t.Contains("combination") || t.Contains("combo"))
            {
                tx.Add("BuySafeCombination"); serviceLabel = "safe combination";
            }
            else if (t == "key" || t == "keys" || t == "hotelkey" || t == "roomkey" || t == "buykey")
            {
                tx.Add("BuyKey"); serviceLabel = "key";
            }
            else if (t.Contains("ignorecrime") || t.Contains("looktheotherway") || t.Contains("lookaway") || t.Contains("letmego") || t.Contains("letmein") || t.Contains("access") || t.Contains("entrance") || t.Contains("bribe") || t.Contains("paycop") || t.Contains("payoff"))
            {
                if (c == "cop" || c == "cop2") { tx.Add("BribeCops"); tx.Add("PayCops1"); tx.Add("PayCops2"); serviceLabel = "bribe"; }
                else if (c == "bouncer" || c == "clerk" || c == "guard" || c == "guard2" || c == "butlerbot") { tx.Add("Bribe"); serviceLabel = "access bribe"; }
                else if (c == "mafia") { tx.Add("ElectionBribe"); serviceLabel = "election bribe"; }
                else { failReason = "seller does not offer a bribe service class=" + npc.agentName + " target=" + Esc(target); return keys; }
            }
            else if (t.Contains("deport"))
            {
                if (c != "clerk") { failReason = "seller does not offer deportation bribe class=" + npc.agentName + " target=" + Esc(target); return keys; }
                tx.Add("BribeDeportation"); serviceLabel = "deportation bribe";
            }
            else if (t.Contains("election"))
            {
                if (c != "mafia") { failReason = "seller does not offer election bribe class=" + npc.agentName + " target=" + Esc(target); return keys; }
                tx.Add("ElectionBribe"); serviceLabel = "election bribe";
            }
            else if (t.Contains("slave") || t.Contains("freedom"))
            {
                if (c != "slavemaster") { failReason = "seller does not sell slaves class=" + npc.agentName + " target=" + Esc(target); return keys; }
                tx.Add("SlavePurchase"); tx.Add("QuestSlavePurchase"); serviceLabel = "slave";
            }
            else if (t.Contains("heal") || t.Contains("treatment"))
            {
                if (c != "doctor") { failReason = "seller does not offer healing class=" + npc.agentName + " target=" + Esc(target); return keys; }
                tx.Add("Heal"); serviceLabel = "heal";
            }
            else if (t.Contains("revive"))
            {
                tx.Add("Revive"); serviceLabel = "revive";
            }
            else if (t.Contains("round"))
            {
                if (c != "bartender") { failReason = "seller does not sell rounds class=" + npc.agentName + " target=" + Esc(target); return keys; }
                tx.Add("BuyRound"); serviceLabel = "round";
            }
            else if (t.Contains("identify") || t == "syringe")
            {
                if (c != "scientist") { failReason = "seller does not offer identify class=" + npc.agentName + " target=" + Esc(target); return keys; }
                tx.Add("IdentifySyringe"); serviceLabel = "identify syringe";
            }
            else if (t.Contains("hire") || t.Contains("assist") || t.Contains("protection") || t.Contains("bodyguard") || t == "join" || t.Contains("hackhelp"))
            {
                if (c == "gangbanger" || c == "gangbangerb" || c == "gorilla") { tx.Add("GangbangerHire"); serviceLabel = "hire"; }
                else if (c == "soldier") { tx.Add("SoldierHire"); serviceLabel = "hire"; }
                else if (c == "hacker") { tx.Add("HackerAssist"); serviceLabel = "assist"; }
                else if (c == "thief") { tx.Add("ThiefAssist"); serviceLabel = "assist"; }
                else if (c == "hobo") { tx.Add("HoboAssist"); serviceLabel = "assist"; }
                else { failReason = "seller does not offer hire or assist class=" + npc.agentName + " target=" + Esc(target); return keys; }
            }
            else serviceTarget = false;
            if (serviceTarget)
            {
                bool keyService = tx.Contains("BuyKey");
                bool safeService = tx.Contains("BuySafeCombination");
                bool syringeService = tx.Contains("IdentifySyringe");
                if ((keyService || safeService) && c != "shopkeeper" && c != "drugdealer" && c != "clerk" && FindDiscountItem(npc, keyService ? "key" : "safecombination") == null)
                {
                    failReason = "seller does not sell that key or combination class=" + npc.agentName + " target=" + Esc(target);
                    return keys;
                }
                foreach (string txName in tx) keys.Add(npc.agentID + "|tx:" + txName);
                label = serviceLabel;
                if (keyService && FindDiscountItem(npc, "key") != null) keys.Add(npc.agentID + "|item:key");
                if (safeService && FindDiscountItem(npc, "safecombination") != null) keys.Add(npc.agentID + "|item:safecombination");
                if (syringeService && FindDiscountItem(npc, "syringe") != null) keys.Add(npc.agentID + "|item:syringe");
                return keys;
            }
            InvItem held = FindDiscountItem(npc, t);
            if (held == null)
            {
                failReason = "discount target is not a service this seller offers or an item they hold target=" + Esc(target) + " class=" + npc.agentName;
                return keys;
            }
            if (held.invItemName == "Money" || held.invItemName == "Fist")
            {
                failReason = "discount target is not sellable item=" + held.invItemName;
                return keys;
            }
            keys.Add(npc.agentID + "|item:" + t);
            label = held.invItemName;
            return keys;
        }

        public static void PrepareDiscountCheck(Agent agent, ParsedReply step, QueueCheck check)
        {
            check.DiscountScopeKeys = new List<string>();
            check.DiscountFailReason = "";
            check.DiscountCountBefore = 0;
            if (agent == null || step == null || step.Verb != "discount") return;
            string label;
            string failReason;
            check.DiscountScopeKeys = DiscountScopeKeys(agent, step.Target, out label, out failReason);
            check.DiscountFailReason = failReason;
            if (check.DiscountScopeKeys.Count > 0)
            {
                int minCount = int.MaxValue;
                foreach (string key in check.DiscountScopeKeys)
                {
                    int count = DiscountSetCounts.ContainsKey(key) ? DiscountSetCounts[key] : 0;
                    if (count < minCount) minCount = count;
                }
                check.DiscountCountBefore = minCount;
            }
        }

        public static int DiscountPercentFor(Agent seller, string scopeSuffix)
        {
            if (seller == null) return 0;
            string sellerName;
            if (!DiscountSellers.TryGetValue(seller.agentID, out sellerName) || sellerName != seller.agentName) return 0;
            int percent;
            if (!Discounts.TryGetValue(seller.agentID + "|" + scopeSuffix, out percent)) return 0;
            return Mathf.Clamp(percent, 0, 90);
        }

        private void Awake()
        {
            Instance = this;
            OllamaUrl = Config.Bind("Ollama", "Url", "http://localhost:11434", "Ollama base URL");
            ModelName = Config.Bind("Ollama", "Model", "qwen3:4b", "Ollama model name");
            PlayerGender = Config.Bind("Player", "Gender", "male", "Player gender for prompt");
            DebugMenuEnabled = Config.Bind("Debug", "Menu", false, "Enable debug features: F8 overlay, F9 debug room, !debug commands. Off by default in release.");
            VerboseLogging = Config.Bind("Debug", "VerboseLogging", false, "Hyper extensive diagnostic logging to BepInEx LogOutput");
            Provider = Config.Bind("Provider", "Type", "ollama", "ollama or openrouter");
            OpenRouterKey = Config.Bind("Provider", "OpenRouterKey", "", "OpenRouter API key, only used when Type is openrouter");
            OpenRouterModel = Config.Bind("Provider", "OpenRouterModel", "deepseek/deepseek-chat", "OpenRouter model id");
            AmountDropping = Config.Bind("QoL", "AmountDropping", true, "Alt-click drops half a stack and shift+right-click drops 1 in single player");
            NoWithdrawal = Config.Bind("Debug", "NoWithdrawal", false, "Debug only: player never gets the Withdrawal status effect (Addict trait, e.g. Businessman cocaine)");
            DumpDialogue = Config.Bind("Debug", "DumpDialogue", false, "Debug only: dump vanilla DialogueNames English rows to BepInEx/config/SorLlmNpc-dialogue.csv on first level load");
            AutoDebugRoom = Config.Bind("Debug", "AutoDebugRoom", false, "Auto-start a single-player run as Businessman (Investment Banker, starts with $300) and spawn the debug room, same as launching with --sor-debugroom");
            try
            {
                foreach (string arg in Environment.GetCommandLineArgs())
                {
                    string a = (arg ?? "").Trim().ToLowerInvariant();
                    if (a == "--sor-debugroom" || a == "-sor-debugroom" || a == "sor-debugroom") quickLaunchArg = true;
                }
            }
            catch { }
            quickLaunchRequested = DebugMenuEnabled.Value && (quickLaunchArg || AutoDebugRoom.Value);
            quickLaunchStageSince = Time.realtimeSinceStartup;
            Harmony harmony = new Harmony("com.jovani.sorllmnpc");
            harmony.PatchAll();
            Logger.LogInfo("SOR LLM NPC version=1.0.1 loaded. Chat option added to NPC interactions.");
            LogHyper("BOOT", "version=1.0.1 dumpDialogue=" + DumpDialogue.Value + " noWithdrawal=" + NoWithdrawal.Value + " amountDropping=" + AmountDropping.Value + " provider=" + Provider.Value + " openRouterModel=" + OpenRouterModel.Value + " openRouterKeyLen=" + (OpenRouterKey.Value != null ? OpenRouterKey.Value.Length : 0) + " ollamaUrl=" + OllamaUrl.Value + " ollamaModel=" + ModelName.Value + " playerGenderCfg=" + PlayerGender.Value + " debugMenu=" + DebugMenuEnabled.Value + " verboseLogging=" + VerboseLogging.Value + " autoDebugRoom=" + AutoDebugRoom.Value + " quickLaunchArg=" + quickLaunchArg + " quickLaunch=" + quickLaunchRequested);
            try
            {
                List<string> patched = new List<string>();
                foreach (System.Reflection.MethodBase method in harmony.GetPatchedMethods()) patched.Add(method.DeclaringType.Name + "." + method.Name);
                LogHyper("BOOT", "harmonyPatchedCount=" + patched.Count + " methods=[" + string.Join(", ", patched.ToArray()) + "]");
            }
            catch (Exception ex) { LogError("BOOT", ex, "listing harmony patched methods"); }
            CheckOllama();
        }

        private static bool ollamaCheckLogged;

        public void CheckOllama()
        {
            Thread t = new Thread(() =>
            {
                bool wasReachable = OllamaReachable;
                try
                {
                    HttpWebRequest req = (HttpWebRequest)WebRequest.Create(OllamaUrl.Value.TrimEnd('/') + "/api/tags");
                    req.Timeout = 3000;
                    using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                    {
                        OllamaReachable = resp.StatusCode == HttpStatusCode.OK;
                        if (!ollamaCheckLogged || wasReachable != OllamaReachable) LogHyper("OLLAMA-CHECK", "url=" + OllamaUrl.Value + " status=" + resp.StatusCode + " reachable=" + OllamaReachable + " was=" + wasReachable);
                    }
                }
                catch (Exception ex)
                {
                    OllamaReachable = false;
                    if (!ollamaCheckLogged || wasReachable) LogHyper("OLLAMA-CHECK", "url=" + OllamaUrl.Value + " reachable=False was=" + wasReachable + " error=" + Esc(ex.Message));
                }
                ollamaCheckLogged = true;
            });
            t.IsBackground = true;
            t.Start();
        }


        private void Update()
        {
            if (Time.time > nextOllamaCheck)
            {
                nextOllamaCheck = Time.time + 30f;
                CheckOllama();
            }
            if (ChatAgent == null && (Input.GetKeyDown(KeyCode.KeypadMultiply) || (Input.GetKey(KeyCode.LeftShift) && Input.GetKeyDown(KeyCode.Alpha8))))
            {
                LogInfo("QuickStart bind pressed");
                StartCoroutine(QuickStartHobo());
            }
            TickQuickLaunch();
            MaintainDebugRoomFreeze();
            TickNoWithdrawal();
            TickDumpDialogue();
            TickPriceOverrides();
            TickPendingTrades();
            if (DebugMenuEnabled.Value && ChatAgent == null && Input.GetKeyDown(KeyCode.F9))
            {
                SpawnDebugRoom();
            }
            if (DebugMenuEnabled.Value && Input.GetKeyDown(KeyCode.F8))
            {
                ShowDebug = !ShowDebug;
                LogHyper("UI", "F8 debug overlay=" + ShowDebug + " chat=" + AgentState(ChatAgent));
            }
            bool quoteKeyConsumed = false;
            if (Input.GetKeyDown(KeyCode.F7) || (ChatAgent == null && Input.GetKeyDown(KeyCode.Quote)) || (ChatAgent != null && InputText.Length == 0 && Input.GetKeyDown(KeyCode.Quote)))
            {
                quoteKeyConsumed = Input.GetKeyDown(KeyCode.Quote);
                ShowLog = !ShowLog;
                LogHyper("UI", "log overlay toggled=" + ShowLog + " chatOpen=" + (ChatAgent != null) + " inputLen=" + InputText.Length);
            }
            if (ChatAgent != null)
            {
                ChatAgent.tempDontMove = true;
                if (Input.GetKeyDown(KeyCode.Escape)) { LogHyper("CHAT", "Escape pressed waiting=" + Waiting + " input=" + Esc(InputText)); CloseChat("escape"); return; }
                foreach (char c in Input.inputString)
                {
                    if (quoteKeyConsumed && (c == '\'' || c == '"'))
                    {
                        quoteKeyConsumed = false;
                    }
                    else if (c == '\b')
                    {
                        if (InputText.Length > 0) InputText = InputText.Substring(0, InputText.Length - 1);
                    }
                    else if (c == '\n' || c == '\r')
                    {
                        if (!Waiting) SendMessage();
                    }
                    else if (c >= ' ' && InputText.Length < 120)
                    {
                        InputText += c;
                    }
                }
                if (!Waiting)
                {
                    try
                    {
                        Agent p = GameController.gameController.playerAgent;
                        if (p != null && (p.talkText == null || p.talkText.myText.text != (InputText.Length > 0 ? InputText : " ")))
                        {
                            p.Say(InputText.Length > 0 ? InputText : " ");
                        }
                        else if (p != null && p.talkText != null)
                        {
                            p.talkText.textTimer = 3f;
                        }
                    }
                    catch (Exception ex) { LogError("CHAT-BUBBLE", ex, "player typing bubble"); }
                }
                else
                {
                    try
                    {
                        if (ChatAgent.talkText == null || ChatAgent.talkText.myText.text != "...") ChatAgent.Say("...");
                        else ChatAgent.talkText.textTimer = 3f;
                    }
                    catch (Exception ex) { LogError("CHAT-BUBBLE", ex, "npc waiting bubble"); }
                }
                Agent player = GameController.gameController != null ? GameController.gameController.playerAgent : null;
                if (player == null || ChatAgent.dead || player.dead || player.health < PlayerHealthAtOpen - 0.5f)
                {
                    LogHyper("CHAT", "auto-close check playerNull=" + (player == null) + " npcDead=" + ChatAgent.dead + " playerDead=" + (player != null && player.dead) + " playerHealth=" + (player != null ? F(player.health) : "n/a") + " healthAtOpen=" + F(PlayerHealthAtOpen) + " waiting=" + Waiting);
                    CloseChat("auto player/npc dead or player hurt");
                    return;
                }
                float dist = Vector2.Distance(player.tr.position, ChatAgent.tr.position);
                if (dist > 6f)
                {
                    LogHyper("CHAT", "auto-close distance dist=" + F(dist) + " limit=6 waiting=" + Waiting + " npc=" + AgentState(ChatAgent));
                    CloseChat("auto distance " + F(dist));
                }
            }
        }


        private void TickPriceOverrides()
        {
            if (Time.time < nextPriceOverrideCheck) return;
            nextPriceOverrideCheck = Time.time + 1f;
            try
            {
                GameController gc = GameController.gameController;
                if (gc == null || gc.sessionDataBig == null || !gc.loadCompleteReally) return;
                string levelKey = gc.sessionDataBig.curLevelActual + "|" + gc.sessionDataBig.curLevel + "|" + gc.sessionDataBig.curLevelEndless + "|" + (gc.levelType ?? "");
                if (lastLoadedLevelKey != "" && lastLoadedLevelKey != levelKey)
                {
                    if (PendingTrades.Count > 0)
                    {
                        foreach (PendingTrade pendingTrade in new List<PendingTrade>(PendingTrades.Values)) CancelPendingTrade(pendingTrade, "floor change", false, "");
                    }
                    if (ActiveHacks.Count > 0)
                    {
                        LogHyper("HACK", "floor change sweeping active hacks count=" + ActiveHacks.Count);
                        foreach (HackRestoreState hackState in new List<HackRestoreState>(ActiveHacks.Values)) RestoreActiveHack(hackState, "floor change");
                    }
                    ReceiveEnabled = false;
                    ReceiveAgentId = -1;
                    ReceiveAmount = 0;
                    BuyRoundDone = false;
                    BuyRoundAgentId = -1;
                    BreakTargetOwners.Clear();
                    TerminalUnlockFailures.Clear();
                    DebugRoomFrozen.Clear();
                    DebugRoomAgents.Clear();
                    DebugRoomSpawned = false;
                    DebugRoomLevel = "";
                    QueueGenerations.Clear();
                    ShortIds.Clear();
                    TradeProposalCounts.Clear();
                    TradeProposalOk.Clear();
                    TradeProposalResults.Clear();
                    DiscountSetCounts.Clear();
                    PriceOverrideSetCounts.Clear();
                    DisplayedTradeIds.Clear();
                    Sheets.Clear();
                    if (PriceOverrides.Count > 0 || Discounts.Count > 0)
                    {
                        LogHyper("HAGGLE", "floor change " + lastLoadedLevelKey + " -> " + levelKey + " clearing priceOverrides=" + PriceOverrides.Count + " discounts=" + Discounts.Count);
                        PriceOverrides.Clear();
                        PriceOverrideSellers.Clear();
                        Discounts.Clear();
                        DiscountLabels.Clear();
                        DiscountSellers.Clear();
                    }
                }
                lastLoadedLevelKey = levelKey;
                if (ActiveHacks.Count > 0)
                {
                    foreach (HackRestoreState hackState in new List<HackRestoreState>(ActiveHacks.Values))
                    {
                        Agent hacker = hackState.Agent;
                        if (hacker == null || hacker.dead) RestoreActiveHack(hackState, "hacker dead/gone");
                        else if (Time.time - hackState.StartedAt > 3f && hacker.job != "HackSomething" && !hacker.isOperating) RestoreActiveHack(hackState, "superseded or job dropped job=" + hacker.job);
                    }
                }
                if (Discounts.Count > 0)
                {
                    List<string> staleDiscounts = new List<string>();
                    foreach (string scopeKey in Discounts.Keys)
                    {
                        int bar = scopeKey.IndexOf('|');
                        int sellerId;
                        if (bar <= 0 || !int.TryParse(scopeKey.Substring(0, bar), out sellerId)) { staleDiscounts.Add(scopeKey); continue; }
                        Agent seller = null;
                        if (gc.agentList != null) foreach (Agent candidate in gc.agentList) if (candidate != null && candidate.agentID == sellerId) { seller = candidate; break; }
                        string sellerClass;
                        if (seller == null || seller.dead || (DiscountSellers.TryGetValue(sellerId, out sellerClass) && seller.agentName != sellerClass)) staleDiscounts.Add(scopeKey);
                    }
                    foreach (string scopeKey in staleDiscounts)
                    {
                        Discounts.Remove(scopeKey);
                        DiscountLabels.Remove(scopeKey);
                        LogHyper("DISCOUNT", "cleared targeted discount for gone/dead/recycled seller scope=" + scopeKey);
                    }
                }
                if (PriceOverrides.Count == 0) return;
                List<int> staleSellers = new List<int>();
                foreach (KeyValuePair<int, string> entry in PriceOverrideSellers)
                {
                    Agent seller = null;
                    if (gc.agentList != null) foreach (Agent candidate in gc.agentList) if (candidate != null && candidate.agentID == entry.Key) { seller = candidate; break; }
                    if (seller == null || seller.dead || seller.agentName != entry.Value) staleSellers.Add(entry.Key);
                }
                foreach (int sellerId in staleSellers)
                {
                    List<string> staleKeys = new List<string>();
                    foreach (string key in PriceOverrides.Keys) if (key.StartsWith(sellerId + "|")) staleKeys.Add(key);
                    foreach (string key in staleKeys) PriceOverrides.Remove(key);
                    PriceOverrideSellers.Remove(sellerId);
                    LogHyper("HAGGLE", "cleared overrides for gone/dead/recycled seller id=" + sellerId + " removed=" + staleKeys.Count);
                }
            }
            catch (Exception ex) { LogError("HAGGLE", ex, "TickPriceOverrides"); }
        }

        private void TickNoWithdrawal()
        {
            if (NoWithdrawal == null || !NoWithdrawal.Value || Time.time < nextWithdrawalCheck) return;
            nextWithdrawalCheck = Time.time + 1f;
            try
            {
                GameController gc = GameController.gameController;
                Agent player = gc != null ? gc.playerAgent : null;
                if (player == null || player.statusEffects == null) return;
                if (player.statusEffects.hasStatusEffect("Withdrawal"))
                {
                    player.statusEffects.RemoveStatusEffect("Withdrawal", showText: false);
                    LogHyper("NO-WITHDRAWAL", "stripped active Withdrawal from player class=" + player.agentName);
                }
            }
            catch (Exception ex) { LogError("NO-WITHDRAWAL", ex, "strip check"); }
        }

        private void TickDumpDialogue()
        {
            if (dialogueDumped || DumpDialogue == null || !DumpDialogue.Value) return;
            try
            {
                GameController gc = GameController.gameController;
                if (gc == null || gc.DialogueNames == null || gc.DialogueNames.Rows == null || gc.DialogueNames.Rows.Count == 0) return;
                if (!gc.loadCompleteReally || gc.playerAgent == null) return;
                dialogueDumped = true;
                string path = System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "SorLlmNpc-dialogue.csv");
                List<string> lines = new List<string>();
                lines.Add("key,english");
                int count = 0;
                for (int i = 0; i < gc.DialogueNames.Rows.Count; i++)
                {
                    string key = gc.DialogueNames.rowNames != null && i < gc.DialogueNames.rowNames.Length ? gc.DialogueNames.rowNames[i] : i.ToString();
                    string english = gc.DialogueNames.Rows[i] != null ? (gc.DialogueNames.Rows[i]._English ?? "") : "";
                    lines.Add("\"" + (key ?? "").Replace("\"", "\"\"") + "\",\"" + english.Replace("\"", "\"\"").Replace("\r", " ").Replace("\n", " ") + "\"");
                    count++;
                }
                System.IO.File.WriteAllLines(path, lines.ToArray());
                LogHyper("DIALOGUE-DUMP", "wrote count=" + count + " path=" + path);
                Logger.LogInfo("Dialogue dump wrote " + count + " rows to " + path);
            }
            catch (Exception ex) { dialogueDumped = true; LogError("DIALOGUE-DUMP", ex, "TickDumpDialogue"); }
        }

        private void SetQuickLaunchStage(int stage, string why)
        {
            quickLaunchStage = stage;
            quickLaunchStageSince = Time.realtimeSinceStartup;
            quickLaunchReadySince = 0f;
            LogHyper("QUICKLAUNCH", "stage=" + stage + " why=" + why);
        }

        private void TickQuickLaunch()
        {
            if (!quickLaunchRequested || quickLaunchStage == 3 || quickLaunchStage < 0) return;
            float now = Time.realtimeSinceStartup;
            if (now < nextQuickLaunchTick) return;
            nextQuickLaunchTick = now + 0.25f;
            try
            {
                GameController gc = GameController.gameController;
                if (gc == null || gc.sessionDataBig == null) return;
                if (now - quickLaunchStageSince > 180f)
                {
                    LogHyper("QUICKLAUNCH", "timeout stage=" + quickLaunchStage + " levelType=" + (gc.levelType ?? "") + " startedGame=" + gc.sessionDataBig.startedGame + " mustSelectCharacter=" + gc.sessionDataBig.mustSelectCharacter + " onMenu=" + (gc.menuGUI != null && gc.menuGUI.onMenu) + " openedCharacterSelect=" + (gc.mainGUI != null && gc.mainGUI.openedCharacterSelect) + " loadCompleteReally=" + gc.loadCompleteReally + " player=" + AgentState(gc.playerAgent));
                    StatusLine = "Quick launch timed out, press F9 for debug room.";
                    SetQuickLaunchStage(-1, "timeout");
                    return;
                }
                if (now >= nextQuickLaunchLog)
                {
                    nextQuickLaunchLog = now + 10f;
                    LogHyper("QUICKLAUNCH", "waiting stage=" + quickLaunchStage + " levelType=" + (gc.levelType ?? "") + " nextLevelType=" + (gc.sessionDataBig.nextLevelType ?? "") + " startedGame=" + gc.sessionDataBig.startedGame + " mustSelectCharacter=" + gc.sessionDataBig.mustSelectCharacter + " onMenu=" + (gc.menuGUI != null && gc.menuGUI.onMenu) + " titleScreen=" + (gc.menuGUI != null && gc.menuGUI.titleScreen) + " openedCharacterSelect=" + (gc.mainGUI != null && gc.mainGUI.openedCharacterSelect) + " loadComplete=" + gc.loadComplete + " loadCompleteReally=" + gc.loadCompleteReally + " player=" + AgentState(gc.playerAgent));
                }
                if (quickLaunchStage == 0)
                {
                    if (gc.levelType == "Normal" && gc.sessionDataBig.startedGame) { SetQuickLaunchStage(2, "already in normal level"); return; }
                    if (gc.levelType == "HomeBase" && gc.sessionDataBig.startedGame) { SetQuickLaunchStage(1, "already in homebase"); return; }
                    if (gc.menuGUI == null || gc.mainGUI == null || gc.playerAgent == null) return;
                    gc.logoAnimationOn = false;
                    gc.sessionDataBig.playedLogoMenuAnimation = true;
                    if (gc.menuGUI.logoMenu != null) gc.menuGUI.logoMenu.finishedAnimation = true;
                    if (!gc.menuGUI.onMenu || gc.menuGUI.curSelected == null) return;
                    if (gc.multiplayerMode) { LogHyper("QUICKLAUNCH", "abort multiplayerMode"); SetQuickLaunchStage(-1, "multiplayer"); return; }
                    LogHyper("QUICKLAUNCH", "menu ready firstStartup=" + gc.menuGUI.firstStartup + " titleScreen=" + gc.menuGUI.titleScreen + " pressing QuickStart then StartGame(1)");
                    gc.menuGUI.PressedQuickStart();
                    gc.menuGUI.PressedStartGame(1);
                    SetQuickLaunchStage(1, "start pressed");
                    return;
                }
                if (quickLaunchStage == 1)
                {
                    if (gc.levelType == "Normal") { SetQuickLaunchStage(2, "normal level reached"); return; }
                    if (gc.levelType != "HomeBase" || gc.mainGUI == null || gc.playerAgent == null) return;
                    CharacterSelect cs = gc.mainGUI.characterSelectScript;
                    if (cs == null) return;
                    if (!gc.mainGUI.openedCharacterSelect)
                    {
                        if (gc.loadComplete && gc.sessionDataBig.mustSelectCharacter && now - quickLaunchStageSince > 2f)
                        {
                            LogHyper("QUICKLAUNCH", "homebase loaded, opening character select");
                            gc.mainGUI.ShowCharacterSelect();
                        }
                        return;
                    }
                    if (!cs.didSetupCharacters2 || cs.selectedInvSlot == null || cs.selectedInvSlot.Length == 0 || cs.selectedInvSlot[0] == null) return;
                    if (cs.choiceAccepted != null && cs.choiceAccepted.Length > 0 && cs.choiceAccepted[0]) { SetQuickLaunchStage(2, "choice already accepted"); return; }
                    int hoboIndex = cs.slotAgentTypes != null ? cs.slotAgentTypes.IndexOf("Businessman") : -1;
                    if (hoboIndex < 0) { LogHyper("QUICKLAUNCH", "abort Businessman slot missing"); SetQuickLaunchStage(-1, "no businessman slot"); return; }
                    try { cs.SetupSlotAgent(hoboIndex, "Businessman", gc.playerAgent); } catch (Exception ex) { LogError("QUICKLAUNCH", ex, "SetupSlotAgent Businessman"); }
                    cs.curSelected[0] = "Businessman";
                    cs.curSelectedNum[0] = hoboIndex;
                    if (cs.unlocked != null && hoboIndex < cs.unlocked.Length) cs.unlocked[hoboIndex] = true;
                    try
                    {
                        if (cs.slotAgent != null && hoboIndex < cs.slotAgent.Length && cs.slotAgent[hoboIndex] != null && cs.slotAgent[hoboIndex].transform.parent != null)
                        {
                            InvSlot slot = cs.slotAgent[hoboIndex].transform.parent.GetComponent<InvSlot>();
                            if (slot != null) cs.selectedInvSlot[0] = slot;
                        }
                    }
                    catch (Exception ex) { LogError("QUICKLAUNCH", ex, "select Businessman slot"); }
                    LogHyper("QUICKLAUNCH", "accepting Businessman index=" + hoboIndex + " selectedSlot=" + (cs.selectedInvSlot[0] != null ? cs.selectedInvSlot[0].slotNumber.ToString() : "null") + " unlocked=" + (cs.unlocked != null && hoboIndex < cs.unlocked.Length && cs.unlocked[hoboIndex]));
                    cs.AcceptChoice(0);
                    if (cs.choiceAccepted[0]) SetQuickLaunchStage(2, "businessman accepted");
                    else LogHyper("QUICKLAUNCH", "AcceptChoice did not accept, will retry");
                    return;
                }
                if (quickLaunchStage == 2)
                {
                    if (gc.levelType != "Normal" || !gc.loadCompleteReally || gc.playerAgent == null || gc.spawnerMain == null) { quickLaunchReadySince = 0f; return; }
                    if (gc.mainGUI != null && gc.mainGUI.openedCharacterSelect) { quickLaunchReadySince = 0f; return; }
                    if (gc.menuGUI != null && gc.menuGUI.onMenu) { quickLaunchReadySince = 0f; return; }
                    if (quickLaunchReadySince == 0f) { quickLaunchReadySince = now; LogHyper("QUICKLAUNCH", "normal level ready, settling player=" + AgentState(gc.playerAgent)); return; }
                    if (now - quickLaunchReadySince < 1.5f) return;
                    LogHyper("QUICKLAUNCH", "spawning debug room player=" + AgentState(gc.playerAgent));
                    SpawnDebugRoom();
                    if (DebugRoomSpawned)
                    {
                        int moneyBefore = PromptBuilder.MoneyOf(gc.playerAgent);
                        if (moneyBefore < 300) gc.playerAgent.inventory.AddItem("Money", 300 - moneyBefore);
                        LogHyper("QUICKLAUNCH", "playerClass=" + gc.playerAgent.agentName + " moneyBefore=" + moneyBefore + " moneyAfter=" + PromptBuilder.MoneyOf(gc.playerAgent));
                        SetQuickLaunchStage(3, "debug room spawned");
                    }
                    else { LogHyper("QUICKLAUNCH", "debug room spawn failed, F9 fallback"); SetQuickLaunchStage(-1, "spawn failed"); }
                    return;
                }
            }
            catch (Exception ex) { LogError("QUICKLAUNCH", ex, "TickQuickLaunch stage=" + quickLaunchStage); }
        }

        private IEnumerator QuickStartHobo()
        {
            GameController gc = GameController.gameController;
            LogHyper("QUICKSTART", "begin gcNull=" + (gc == null) + " mainGUINull=" + (gc == null || gc.mainGUI == null) + " player=" + AgentState(gc != null ? gc.playerAgent : null));
            if (gc == null || gc.mainGUI == null) { LogHyper("QUICKSTART", "abort gc/mainGUI null"); yield break; }
            LogInfo("QuickStart openedCharacterSelect=" + gc.mainGUI.openedCharacterSelect + " levelType=" + gc.levelType);
            if (!gc.mainGUI.openedCharacterSelect)
            {
                gc.mainGUI.ShowCharacterSelect();
                float waited = 0f;
                while (!gc.mainGUI.openedCharacterSelect && waited < 10f)
                {
                    waited += Time.deltaTime;
                    yield return null;
                }
                LogInfo("QuickStart after show opened=" + gc.mainGUI.openedCharacterSelect + " waited=" + waited);
                yield return new WaitForSeconds(0.5f);
            }
            CharacterSelect cs = gc.mainGUI.characterSelectScript;
            LogHyper("QUICKSTART", "characterSelectNull=" + (cs == null) + " opened=" + gc.mainGUI.openedCharacterSelect);
            if (cs == null) { LogHyper("QUICKSTART", "abort characterSelectScript null"); yield break; }
            cs.SetupSlotAgent(0, "Businessman", gc.playerAgent);
            cs.curSelected[0] = "Businessman";
            cs.curSelectedNum[0] = 0;
            yield return null;
            LogHyper("QUICKSTART", "slot0 selected=" + Esc(cs.curSelected[0]) + " selectedNum=" + cs.curSelectedNum[0] + " invSlotNull=" + (cs.selectedInvSlot[0] == null) + " choiceAccepted=" + cs.choiceAccepted[0]);
            if (cs.selectedInvSlot[0] != null && !cs.choiceAccepted[0])
            {
                LogHyper("QUICKSTART", "calling AcceptChoice(0)");
                cs.AcceptChoice(0);
                LogHyper("QUICKSTART", "after AcceptChoice choiceAccepted=" + cs.choiceAccepted[0] + " player=" + AgentState(gc.playerAgent));
            }
            else
            {
                LogWarning("QuickStartHobo: no slot selected slot=" + (cs.selectedInvSlot[0] != null) + " accepted=" + cs.choiceAccepted[0]);
            }
        }


        public static void FreezeDebugRoomAgent(Agent agent)
        {
            if (agent == null || agent.dead) return;
            agent.tempDontMove = true;
            agent.opponent = null;
            agent.opponentID = -1;
            if (agent.job != "Follow")
            {
                agent.job = "";
                agent.jobCode = jobType.None;
            }
            try { agent.SetDefaultGoal("DoNothing"); } catch { }
            try { if (agent.brain != null && agent.brain.Goals != null) agent.brain.Goals.Clear(); } catch { }
        }

        private void MaintainDebugRoomFreeze()
        {
            if (DebugRoomFrozen.Count == 0 || Time.time < nextDebugRoomFreeze) return;
            nextDebugRoomFreeze = Time.time + 0.25f;
            try
            {
                GameController gc = GameController.gameController;
                if (gc == null || gc.agentList == null) return;
                List<int> stale = new List<int>();
                foreach (KeyValuePair<int, string> entry in DebugRoomFrozen)
                {
                    Agent found = null;
                    foreach (Agent candidate in gc.agentList)
                    {
                        if (candidate != null && candidate.agentID == entry.Key && candidate.agentName == entry.Value) { found = candidate; break; }
                    }
                    if (found == null || found.dead) { stale.Add(entry.Key); continue; }
                    if (ChatAgent != null && ChatAgent.agentID == entry.Key) { found.tempDontMove = true; continue; }
                    FreezeDebugRoomAgent(found);
                }
                foreach (int id in stale) DebugRoomFrozen.Remove(id);
            }
            catch (Exception ex) { LogError("DEBUGROOM", ex, "MaintainDebugRoomFreeze"); }
        }

        private const int DebugRoomHalfWidthTiles = 29;
        private const int DebugRoomBottomTiles = 14;
        private const int DebugRoomTopTiles = 62;

        private bool TryChooseCarveOrigin(GameController gc, Vector3 playerPos, out int originTileX, out int originTileY, out string reason)
        {
            originTileX = 0;
            originTileY = 0;
            reason = "";
            if (gc.streamingWorld) { reason = "streamingWorld"; return false; }
            TileInfo ti = gc.tileInfo;
            if (ti == null || ti.tileArray == null) { reason = "tileInfo/tileArray null"; return false; }
            if (ti.tileArray.GetLength(0) < 160 || ti.tileArray.GetLength(1) < 160) { reason = "tileArray dims=" + ti.tileArray.GetLength(0) + "x" + ti.tileArray.GetLength(1); return false; }
            int[,] penalty = new int[160, 160];
            for (int x = 0; x < 160; x++)
            {
                for (int y = 0; y < 160; y++)
                {
                    TileData td = ti.tileArray[x, y];
                    if (td == null) continue;
                    int p = 0;
                    if (td.floorMaterial == floorMaterialType.ClearFloor) p += 1;
                    else if (td.floorMaterial != floorMaterialType.None) p += 4;
                    if (td.wallMaterial == wallMaterialType.Door || td.wallMaterial == wallMaterialType.DoorOpen || td.wallMaterial == wallMaterialType.Window || td.wallMaterial == wallMaterialType.Bars || td.wallMaterial == wallMaterialType.BarbedWire || td.wallMaterial == wallMaterialType.LockdownWall) p += 20;
                    else if (td.wallMaterial != wallMaterialType.None) p += 1;
                    if (td.solidObject) p += 8;
                    if (td.hole || td.water) p += 2;
                    penalty[x, y] = p;
                }
            }
            if (gc.objectRealList != null)
            {
                foreach (ObjectReal obj in gc.objectRealList)
                {
                    if (obj == null || obj.destroyed || obj.tr == null) continue;
                    string low = (obj.objectName ?? "").ToLowerInvariant();
                    if (low == "wall" || low == "floor") continue;
                    int tx = (int)((obj.tr.position.x + 0.32f) / 0.64f);
                    int ty = (int)((obj.tr.position.y + 0.32f) / 0.64f);
                    if (tx >= 0 && tx < 160 && ty >= 0 && ty < 160) penalty[tx, ty] += 25;
                }
            }
            if (gc.agentList != null)
            {
                foreach (Agent a in gc.agentList)
                {
                    if (a == null || a.dead || a.tr == null) continue;
                    int tx = (int)((a.tr.position.x + 0.32f) / 0.64f);
                    int ty = (int)((a.tr.position.y + 0.32f) / 0.64f);
                    if (tx >= 0 && tx < 160 && ty >= 0 && ty < 160) penalty[tx, ty] += (a.isPlayer != 0) ? 1000 : 25;
                }
            }
            int[,] prefix = new int[161, 161];
            for (int x = 0; x < 160; x++)
            {
                int rowSum = 0;
                for (int y = 0; y < 160; y++)
                {
                    rowSum += penalty[x, y];
                    prefix[x + 1, y + 1] = prefix[x, y + 1] + rowSum;
                }
            }
            int rectW = DebugRoomHalfWidthTiles * 2 + 3;
            int rectH = DebugRoomBottomTiles + DebugRoomTopTiles + 3;
            int bestScore = int.MaxValue;
            float bestDist = float.MaxValue;
            int bestX = -1;
            int bestY = -1;
            for (int ox = DebugRoomHalfWidthTiles + 2; ox + DebugRoomHalfWidthTiles + 1 <= 158; ox += 2)
            {
                for (int oy = DebugRoomBottomTiles + 2; oy + DebugRoomTopTiles + 1 <= 158; oy += 2)
                {
                    int x0 = ox - DebugRoomHalfWidthTiles - 1;
                    int y0 = oy - DebugRoomBottomTiles - 1;
                    int x1 = x0 + rectW;
                    int y1 = y0 + rectH;
                    int score = prefix[x1, y1] - prefix[x0, y1] - prefix[x1, y0] + prefix[x0, y0];
                    float dist = Vector2.Distance(playerPos, new Vector2(ox * 0.64f, oy * 0.64f));
                    if (score < bestScore || (score == bestScore && dist < bestDist))
                    {
                        bestScore = score;
                        bestDist = dist;
                        bestX = ox;
                        bestY = oy;
                    }
                }
            }
            if (bestX < 0) { reason = "no candidate rect fits level bounds"; return false; }
            originTileX = bestX;
            originTileY = bestY;
            int voidTiles = 0;
            int realFloorTiles = 0;
            int wallTiles = 0;
            int specialWallTiles = 0;
            for (int x = bestX - DebugRoomHalfWidthTiles; x <= bestX + DebugRoomHalfWidthTiles; x++)
            {
                for (int y = bestY - DebugRoomBottomTiles; y <= bestY + DebugRoomTopTiles; y++)
                {
                    TileData td = ti.tileArray[x, y];
                    if (td == null) { voidTiles++; continue; }
                    if (td.floorMaterial == floorMaterialType.None && td.wallMaterial == wallMaterialType.None) voidTiles++;
                    if (td.floorMaterial != floorMaterialType.None && td.floorMaterial != floorMaterialType.ClearFloor) realFloorTiles++;
                    if (td.wallMaterial == wallMaterialType.Door || td.wallMaterial == wallMaterialType.DoorOpen || td.wallMaterial == wallMaterialType.Window || td.wallMaterial == wallMaterialType.Bars || td.wallMaterial == wallMaterialType.BarbedWire || td.wallMaterial == wallMaterialType.LockdownWall) specialWallTiles++;
                    else if (td.wallMaterial != wallMaterialType.None) wallTiles++;
                }
            }
            int objectsInRect = 0;
            int agentsInRect = 0;
            if (gc.objectRealList != null)
            {
                foreach (ObjectReal obj in gc.objectRealList)
                {
                    if (obj == null || obj.destroyed || obj.tr == null) continue;
                    string low = (obj.objectName ?? "").ToLowerInvariant();
                    if (low == "wall" || low == "floor") continue;
                    int tx = (int)((obj.tr.position.x + 0.32f) / 0.64f);
                    int ty = (int)((obj.tr.position.y + 0.32f) / 0.64f);
                    if (tx >= bestX - DebugRoomHalfWidthTiles && tx <= bestX + DebugRoomHalfWidthTiles && ty >= bestY - DebugRoomBottomTiles && ty <= bestY + DebugRoomTopTiles) objectsInRect++;
                }
            }
            if (gc.agentList != null)
            {
                foreach (Agent a in gc.agentList)
                {
                    if (a == null || a.dead || a.isPlayer != 0 || a.tr == null) continue;
                    int tx = (int)((a.tr.position.x + 0.32f) / 0.64f);
                    int ty = (int)((a.tr.position.y + 0.32f) / 0.64f);
                    if (tx >= bestX - DebugRoomHalfWidthTiles && tx <= bestX + DebugRoomHalfWidthTiles && ty >= bestY - DebugRoomBottomTiles && ty <= bestY + DebugRoomTopTiles) agentsInRect++;
                }
            }
            if (realFloorTiles > 200 || objectsInRect > 10 || agentsInRect > 3 || specialWallTiles > 20)
            {
                reason = "carve rect overlaps real map too much realFloorTiles=" + realFloorTiles + " objectsInRect=" + objectsInRect + " agentsInRect=" + agentsInRect + " specialWallTiles=" + specialWallTiles + " score=" + bestScore;
                LogHyper("DEBUGROOM", "carve rejected " + reason);
                return false;
            }
            LogHyper("DEBUGROOM", "carve originTile=" + bestX + "," + bestY + " originWorld=" + (bestX * 0.64f) + "," + (bestY * 0.64f) + " interiorTiles=" + (DebugRoomHalfWidthTiles * 2 + 1) + "x" + (DebugRoomBottomTiles + DebugRoomTopTiles + 1) + " score=" + bestScore + " voidTiles=" + voidTiles + " realFloorTiles=" + realFloorTiles + " wallTiles=" + wallTiles + " specialWallTiles=" + specialWallTiles + " objectsInRect=" + objectsInRect + " agentsInRect=" + agentsInRect + " playerPos=" + playerPos);
            return true;
        }

        private bool CarveDebugRoom(GameController gc, int originTileX, int originTileY)
        {
            float startTime = Time.realtimeSinceStartup;
            TileInfo ti = gc.tileInfo;
            int xMin = originTileX - DebugRoomHalfWidthTiles;
            int xMax = originTileX + DebugRoomHalfWidthTiles;
            int yMin = originTileY - DebugRoomBottomTiles;
            int yMax = originTileY + DebugRoomTopTiles;
            int wallsCleared = 0;
            int specialSkipped = 0;
            int floorsLaid = 0;
            int overlayCleared = 0;
            HashSet<GameObject> wallObjects = new HashSet<GameObject>();
            for (int x = xMin; x <= xMax; x++)
            {
                for (int y = yMin; y <= yMax; y++)
                {
                    TileData td = ti.tileArray[x, y];
                    if (td == null) continue;
                    bool specialTile = td.wallMaterial == wallMaterialType.Door || td.wallMaterial == wallMaterialType.DoorOpen || td.wallMaterial == wallMaterialType.Window || td.wallMaterial == wallMaterialType.Bars || td.wallMaterial == wallMaterialType.BarbedWire || td.wallMaterial == wallMaterialType.LockdownWall;
                    if (specialTile)
                    {
                        specialSkipped++;
                        continue;
                    }
                    else if (td.wallMaterial != wallMaterialType.None)
                    {
                        wallsCleared++;
                        if (ti.tilemapWalls != null && ti.tilemapWalls.GetTile(x, y, 0) != -1) ti.tilemapWalls.SetTile(x, y, 0, -1);
                        if (ti.tilemapWallTops != null && y + 1 < 160)
                        {
                            for (int layer = 0; layer < 10; layer++)
                            {
                                if (ti.tilemapWallTops.GetTile(x, y + 1, layer) != -1) ti.tilemapWallTops.SetTile(x, y + 1, layer, -1);
                            }
                        }
                        if (ti.tilemapShadows != null)
                        {
                            if (x + 1 < 160 && ti.tilemapShadows.GetTile(x + 1, y, 0) != -1) ti.tilemapShadows.SetTile(x + 1, y, 0, -1);
                            if (y + 1 < 160 && ti.tilemapShadows.GetTile(x, y + 1, 0) != -1) ti.tilemapShadows.SetTile(x, y + 1, 0, -1);
                            if (x + 1 < 160 && y + 1 < 160 && ti.tilemapShadows.GetTile(x + 1, y + 1, 0) != -1) ti.tilemapShadows.SetTile(x + 1, y + 1, 0, -1);
                        }
                        if (td.wallCollider != null && td.wallCollider.gameObject != null) wallObjects.Add(td.wallCollider.gameObject);
                        else
                        {
                            GameObject overlap = ti.IsOverlapping(new Vector2(x * 0.64f, y * 0.64f + 0.12f), "Wall");
                            if (overlap != null) wallObjects.Add(overlap);
                        }
                        td.wallSide = wallSideType.None;
                        td.destroyedWall = true;
                        td.wallMaterial = wallMaterialType.None;
                        td.wallCollider = null;
                        td.wallColliderUnreachable = null;
                    }
                    if (td.floorMaterial != floorMaterialType.Normal) floorsLaid++;
                    td.floorMaterial = floorMaterialType.Normal;
                    td.floorMaterialOffset = 110;
                    td.floorTileBeforeOffset = 1;
                    td.floorMaterial3 = floorMaterialType.None;
                    td.floorMaterial4 = floorMaterialType.None;
                    td.hole = false;
                    td.water = false;
                    td.ice = false;
                    td.organic = false;
                    td.conveyorBelt = false;
                    td.dangerousToWalk = false;
                    td.solidObject = false;
                    td.privateProperty = 0;
                    td.privateProperty2 = 0;
                    td.prison = 0;
                    if (ti.tilemapFloors != null) ti.tilemapFloors.SetTile(x, y, 0, 111);
                    if (ti.tilemapFloors2 != null && ti.tilemapFloors2.GetTile(x, y, 0) != -1) { ti.tilemapFloors2.SetTile(x, y, 0, -1); overlayCleared++; }
                    if (ti.tilemapFloors3 != null && ti.tilemapFloors3.GetTile(x, y, 0) != -1) { ti.tilemapFloors3.SetTile(x, y, 0, -1); overlayCleared++; }
                    if (ti.tilemapFloors4 != null && ti.tilemapFloors4.GetTile(x, y, 0) != -1) { ti.tilemapFloors4.SetTile(x, y, 0, -1); overlayCleared++; }
                }
            }
            int wallObjectsOff = 0;
            foreach (GameObject go in wallObjects)
            {
                if (go == null) continue;
                try
                {
                    GraphUpdateScene graphUpdate = go.GetComponent<GraphUpdateScene>();
                    if (graphUpdate != null) graphUpdate.Apply();
                }
                catch (Exception ex) { LogError("DEBUGROOM", ex, "carve graph update"); }
                go.SetActive(false);
                wallObjectsOff++;
            }
            if (gc.collidersList != null && wallObjects.Count > 0) gc.collidersList.RemoveAll(c => c != null && c.go != null && wallObjects.Contains(c.go));
            int borderBuilt = 0;
            int borderExisting = 0;
            int borderOpenings = 0;
            int borderRebuilt = 0;
            for (int x = xMin - 1; x <= xMax + 1; x++)
            {
                for (int y = yMin - 1; y <= yMax + 1; y++)
                {
                    if (x > xMin - 1 && x < xMax + 1 && y > yMin - 1 && y < yMax + 1) continue;
                    TileData td = ti.tileArray[x, y];
                    if (td == null) continue;
                    if (td.wallMaterial == wallMaterialType.Door || td.wallMaterial == wallMaterialType.DoorOpen || td.wallMaterial == wallMaterialType.Window)
                    {
                        borderOpenings++;
                        ti.BuildWallTileAtPosition(x * 0.64f, y * 0.64f, wallMaterialType.Normal);
                        borderBuilt++;
                    }
                    else if (td.wallMaterial == wallMaterialType.None || td.destroyedWall)
                    {
                        ti.BuildWallTileAtPosition(x * 0.64f, y * 0.64f, wallMaterialType.Normal);
                        borderBuilt++;
                    }
                    else if (td.wallCollider == null || td.wallCollider.gameObject == null || !td.wallCollider.gameObject.activeSelf)
                    {
                        td.destroyedWall = false;
                        ti.BuildWallTileAtPosition(x * 0.64f, y * 0.64f, wallMaterialType.Normal);
                        borderBuilt++;
                        borderRebuilt++;
                    }
                    else
                    {
                        borderExisting++;
                        try { ti.SetupWallTile(x, y, true); } catch (Exception ex) { LogError("DEBUGROOM", ex, "carve border SetupWallTile " + x + "," + y); }
                    }
                }
            }
            int outsideRebuilt = 0;
            if (wallObjects.Count > 0)
            {
                for (int x = 0; x < 160; x++)
                {
                    for (int y = 0; y < 160; y++)
                    {
                        if (x >= xMin - 1 && x <= xMax + 1 && y >= yMin - 1 && y <= yMax + 1) continue;
                        TileData otd = ti.tileArray[x, y];
                        if (otd == null || otd.wallMaterial == wallMaterialType.None || otd.destroyedWall) continue;
                        if (otd.wallCollider == null || otd.wallCollider.gameObject == null || !wallObjects.Contains(otd.wallCollider.gameObject)) continue;
                        otd.wallCollider = null;
                        otd.wallColliderUnreachable = null;
                        ti.BuildWallTileAtPosition(x * 0.64f, y * 0.64f, otd.wallMaterial);
                        outsideRebuilt++;
                    }
                }
            }
            if (outsideRebuilt > 0) LogHyper("DEBUGROOM", "carve rebuilt outside wall tiles sharing deactivated merged colliders count=" + outsideRebuilt);
            for (int x = xMin; x <= xMax; x++)
            {
                try { ti.SetupFloorTile(x, yMin, 0); } catch { }
                try { ti.SetupFloorTile(x, yMax, 0); } catch { }
            }
            for (int y = yMin; y <= yMax; y++)
            {
                try { ti.SetupFloorTile(xMin, y, 0); } catch { }
                try { ti.SetupFloorTile(xMax, y, 0); } catch { }
            }
            if (ti.tilemapFloors != null) ti.tilemapFloors.Build();
            if (overlayCleared > 0)
            {
                if (ti.tilemapFloors2 != null) ti.tilemapFloors2.Build();
                if (ti.tilemapFloors3 != null) ti.tilemapFloors3.Build();
                if (ti.tilemapFloors4 != null) ti.tilemapFloors4.Build();
            }
            if (ti.tilemapWalls != null) ti.tilemapWalls.Build();
            if (ti.tilemapWallTops != null) ti.tilemapWallTops.Build();
            if (ti.tilemapShadows != null) ti.tilemapShadows.Build();
            ti.DirtyWalls();
            LogHyper("DEBUGROOM", "carve done interior=" + xMin + ".." + xMax + "," + yMin + ".." + yMax + " wallsCleared=" + wallsCleared + " specialSkipped=" + specialSkipped + " floorsLaid=" + floorsLaid + " overlayCleared=" + overlayCleared + " wallObjectsOff=" + wallObjectsOff + " borderBuilt=" + borderBuilt + " borderExisting=" + borderExisting + " borderOpeningsSealed=" + borderOpenings + " borderRebuilt=" + borderRebuilt + " elapsedMs=" + (int)((Time.realtimeSinceStartup - startTime) * 1000f));
            return true;
        }

        private Vector3 ChooseDebugRoomOriginLegacy(GameController gc, Vector3 playerPos)
        {
            Vector3 best = playerPos;
            int bestScore = int.MaxValue;
            float bestDist = float.MaxValue;
            for (float cx = 19.2f; cx <= 83.2f; cx += 6.4f)
            {
                for (float cy = 12.8f; cy <= 57.6f; cy += 6.4f)
                {
                    int score = 0;
                    if (gc.objectRealList != null)
                    {
                        foreach (ObjectReal obj in gc.objectRealList)
                        {
                            if (obj == null || obj.destroyed || obj.tr == null) continue;
                            Vector3 p = obj.tr.position;
                            if (p.x < cx - 19.2f || p.x > cx + 19.2f || p.y < cy - 9.6f || p.y > cy + 41.6f) continue;
                            string low = (obj.objectName ?? "").ToLowerInvariant();
                            score += (low == "wall" || low == "floor") ? 1 : 4;
                        }
                    }
                    if (gc.agentList != null)
                    {
                        foreach (Agent a in gc.agentList)
                        {
                            if (a == null || a.dead || a.isPlayer != 0 || a.tr == null) continue;
                            Vector3 p = a.tr.position;
                            if (p.x >= cx - 19.2f && p.x <= cx + 19.2f && p.y >= cy - 9.6f && p.y <= cy + 41.6f) score += 8;
                        }
                    }
                    float dist = Vector2.Distance(playerPos, new Vector2(cx, cy));
                    if (score < bestScore || (score == bestScore && dist < bestDist))
                    {
                        bestScore = score;
                        bestDist = dist;
                        best = new Vector3(cx, cy, 0f);
                    }
                }
            }
            LogHyper("DEBUGROOM", "origin chosen=" + best + " overlapScore=" + bestScore + " playerPos=" + playerPos + " footprint=x+-19.2 y-9.6..+41.6");
            return best;
        }

        private static string DebugRoomLevelKey(GameController gc)
        {
            if (gc == null || gc.sessionDataBig == null) return gc != null ? (gc.levelType ?? "") : "";
            return gc.sessionDataBig.curLevelActual + "|" + gc.sessionDataBig.curLevel + "|" + gc.sessionDataBig.curLevelEndless + "|" + (gc.levelType ?? "");
        }

        private static void FillDebugContainer(ObjectReal container, string kind, string[] poolNames, int[] poolMin, int[] poolMax)
        {
            if (container == null || container.objectInvDatabase == null)
            {
                LogHyper("DEBUGROOM", kind + " fill skipped, " + kind + " or objectInvDatabase null");
                return;
            }
            int pick = Rng.Next(poolNames.Length);
            string itemName = poolNames[pick];
            int count = poolMin[pick] >= poolMax[pick] ? poolMin[pick] : Rng.Next(poolMin[pick], poolMax[pick] + 1);
            InvItem added = container.objectInvDatabase.AddItem(itemName, count);
            if (added == null)
            {
                LogHyper("DEBUGROOM", kind + " fill FAILED AddItem returned null item=" + itemName + " count=" + count + " " + kind + "=" + ShortIds.Label(container.objectName, container.GetInstanceID()));
                return;
            }
            LogHyper("DEBUGROOM", kind + " filled " + kind + "=" + ShortIds.Label(container.objectName, container.GetInstanceID()) + " item=" + itemName + " count=" + count);
        }

        private static void FillDebugChest(ObjectReal chest)
        {
            string[] poolNames = { "Pistol", "Shotgun", "Revolver", "Knife", "BaseballBat", "Crowbar", "Sword", "Axe", "Taser", "Grenade", "Fud", "HamSandwich", "BaconCheeseburger", "Banana", "Beer", "Whiskey", "Cocktail", "FirstAidKit", "BloodBag", "Antidote", "Lockpick", "Key", "SafeCombination", "HackingTool", "Wrench", "Handcuffs", "Cigarettes", "Laptop", "HardDrive", "CircuitBoard", "SignedBaseball", "Cologne", "Money" };
            int[] poolMin = { 8, 4, 4, 40, 40, 40, 40, 40, 1, 1, 2, 1, 1, 2, 1, 1, 1, 1, 1, 1, 2, 1, 1, 1, 40, 1, 1, 1, 1, 1, 1, 1, 20 };
            int[] poolMax = { 24, 10, 10, 100, 100, 100, 100, 100, 1, 3, 5, 3, 2, 5, 4, 1, 1, 1, 1, 1, 5, 1, 1, 1, 100, 1, 3, 1, 1, 3, 1, 1, 80 };
            FillDebugContainer(chest, "chest", poolNames, poolMin, poolMax);
        }

        private static void FillDebugTrash(ObjectReal trash)
        {
            string[] poolNames = { "Fud", "HotFud", "Banana", "BananaPeel", "HamSandwich", "BaconCheeseburger", "Beer", "Cigarettes", "CigaretteLighter", "Rag", "Rock", "CardboardBox", "Tooth", "Money" };
            int[] poolMin = { 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1 };
            int[] poolMax = { 3, 2, 3, 2, 1, 1, 2, 3, 1, 1, 2, 1, 1, 15 };
            FillDebugContainer(trash, "trash", poolNames, poolMin, poolMax);
        }

        private static int DebugChunkId(GameController gc)
        {
            int maxChunk = 900000;
            try
            {
                if (gc != null && gc.loadLevel != null && gc.loadLevel.levelChunks != null)
                {
                    foreach (Chunk chunk in gc.loadLevel.levelChunks)
                    {
                        if (chunk != null && chunk.chunkID > maxChunk) maxChunk = chunk.chunkID;
                    }
                }
            }
            catch { }
            return maxChunk + 100;
        }

        private static void SetupDebugDoor(GameController gc, Door door, bool shell)
        {
            if (door == null) return;
            int chunk = DebugChunkId(gc);
            int owner = 990001;
            Vector3 pos = door.tr.position;
            door.startingChunk = chunk;
            door.startingSector = 0;
            door.owner = owner;
            door.extraVar = 8;
            Vector3 helperPos = new Vector3(pos.x, pos.y + 0.64f, pos.z);
            Vector3 helper2Pos = new Vector3(pos.x, pos.y + 0.26f, pos.z);
            door.SpawnActions(helperPos, helper2Pos, owner, chunk, "N", 8, door.objectCollider != null ? door.objectCollider : door.GetComponent<BoxCollider2D>(), null);
            door.canComeIn = false;
            door.noEntryCleared = false;
            door.immediateInteractions = false;
            if (!shell && door.doorHelper != null) door.doorHelper.tr.position = new Vector3(pos.x, pos.y + 6.4f, pos.z);
            if (!door.locked) door.Lock();
            LogHyper("DEBUGROOM", "door setup " + ShortIds.Label(door.objectName, door.GetInstanceID()) + " shell=" + shell + " locked=" + door.locked + " owner=" + door.owner + " chunk=" + door.startingChunk + " canComeIn=" + door.canComeIn + " noEntryCleared=" + door.noEntryCleared + " dir=" + door.direction + " helperPos=" + (door.doorHelper != null ? door.doorHelper.tr.position.ToString() : "null"));
        }

        public void SpawnDebugRoom()
        {
            try
            {
                GameController gc = GameController.gameController;
                if (gc == null || gc.playerAgent == null || gc.spawnerMain == null)
                {
                    LogHyper("DEBUGROOM", "abort gc/player/spawner null");
                    StatusLine = "Debug room: no player yet.";
                    return;
                }
                if (!gc.serverPlayer)
                {
                    LogHyper("DEBUGROOM", "abort not serverPlayer, single player only");
                    StatusLine = "Debug room: single player only.";
                    return;
                }
                Agent player = gc.playerAgent;
                bool roomAlive = false;
                if (gc.agentList != null)
                {
                    foreach (Agent candidate in gc.agentList)
                    {
                        string roomClass;
                        if (candidate != null && DebugRoomAgents.TryGetValue(candidate.agentID, out roomClass) && candidate.agentName == roomClass) { roomAlive = true; break; }
                    }
                }
                if (DebugRoomSpawned && roomAlive && DebugRoomLevel == DebugRoomLevelKey(gc))
                {
                    player.movement.Teleport(new Vector3(DebugRoomOrigin.x, DebugRoomOrigin.y - 1.6f, 0f));
                    LogHyper("DEBUGROOM", "teleported player back to room origin=" + DebugRoomOrigin + " frozen=" + DebugRoomFrozen.Count);
                    StatusLine = "Debug room.";
                    return;
                }
                DebugRoomFrozen.Clear();
                DebugRoomAgents.Clear();
                Vector3 origin;
                int carveTileX;
                int carveTileY;
                string carveReason;
                if (TryChooseCarveOrigin(gc, player.tr.position, out carveTileX, out carveTileY, out carveReason))
                {
                    origin = new Vector3(carveTileX * 0.64f, carveTileY * 0.64f, 0f);
                    try { CarveDebugRoom(gc, carveTileX, carveTileY); }
                    catch (Exception ex) { LogError("DEBUGROOM", ex, "CarveDebugRoom partial, spawning at carve origin anyway"); }
                }
                else
                {
                    LogHyper("DEBUGROOM", "carve fallback reason=" + carveReason + " using legacy origin");
                    origin = ChooseDebugRoomOriginLegacy(gc, player.tr.position);
                }
                DebugRoomOrigin = origin;
                DebugRoomLevel = DebugRoomLevelKey(gc);
                string[] objectTypes = { "Door", "Safe", "ChestBasic", "TrashCan", "SwitchBasic", "Television", "Shelf", "SecurityCam" };
                string[] classTypes = { "Cop", "Thief", "Bartender", "Shopkeeper", "Doctor", "Hacker", "Gangbanger", "Hobo", "Scientist", "UpperCruster" };
                List<ObjectReal> spawnedObjects = new List<ObjectReal>();
                List<Agent> spawnedAgents = new List<Agent>();
                int objectOk = 0;
                int agentOk = 0;
                for (int col = 0; col < objectTypes.Length; col++)
                {
                    for (int row = 0; row < 3; row++)
                    {
                        Vector3 pos = new Vector3(origin.x + (col - 3.5f) * 3.2f, origin.y + 4.8f + row * 3.2f, 0f);
                        try
                        {
                            ObjectReal obj = gc.spawnerMain.spawnObjectReal(pos, null, objectTypes[col]);
                            if (obj == null) { LogHyper("DEBUGROOM", "object spawn null type=" + objectTypes[col] + " pos=" + pos); continue; }
                            Door door = obj as Door;
                            if (door != null) SetupDebugDoor(gc, door, false);
                            Safe safe = obj as Safe;
                            if (safe != null) { safe.startingChunk = DebugChunkId(gc); safe.locked = true; }
                            spawnedObjects.Add(obj);
                            objectOk++;
                            LogHyper("DEBUGROOM", "object " + ShortIds.Label(obj.objectName, obj.GetInstanceID()) + " pos=" + obj.tr.position + " chunk=" + obj.startingChunk + " locked=" + ((door != null && door.locked) || (safe != null && safe.locked)));
                        }
                        catch (Exception ex) { LogError("DEBUGROOM", ex, "spawn object " + objectTypes[col]); }
                    }
                }
                for (int col = 0; col < classTypes.Length; col++)
                {
                    for (int row = 0; row < 2; row++)
                    {
                        Vector3 pos = new Vector3(origin.x + (col - 4.5f) * 3.2f, origin.y - 4.8f - row * 3.2f, 0f);
                        try
                        {
                            Agent npc = gc.spawnerMain.SpawnAgent(pos, null, classTypes[col]);
                            if (npc == null) { LogHyper("DEBUGROOM", "agent spawn null type=" + classTypes[col] + " pos=" + pos); continue; }
                            DebugRoomFrozen[npc.agentID] = npc.agentName;
                            DebugRoomAgents[npc.agentID] = npc.agentName;
                            FreezeDebugRoomAgent(npc);
                            spawnedAgents.Add(npc);
                            agentOk++;
                            LogHyper("DEBUGROOM", "agent " + npc.agentName + " (" + npc.agentName + " #" + ShortIds.For(npc.agentName, npc.agentID) + ") id=" + npc.agentID + " pos=" + npc.tr.position);
                        }
                        catch (Exception ex) { LogError("DEBUGROOM", ex, "spawn agent " + classTypes[col]); }
                    }
                }
                string[] buildingTypes = { "Bar", "Shop", "House", "PoliceStation", "Hospital", "Bank", "Casino", "Lab", "DrugDen", "Hideout", "Hotel", "Prison" };
                string[] buildingNpcs = { "Bartender", "Shopkeeper", "UpperCruster", "Cop", "Doctor", "Shopkeeper", "Gangbanger", "Scientist", "Thief", "Hacker", "UpperCruster", "Cop" };
                string[] buildingObjects = { "Jukebox", "Counter", "Bed", "Computer", "CapsuleMachine", "ATMMachine", "SlotMachine", "CloneMachine", "Plant", "Generator", "Bathtub", "Toilet" };
                int buildingOk = 0;
                for (int b = 0; b < buildingTypes.Length; b++)
                {
                    float bx = origin.x + ((b % 4) - 1.5f) * 9.6f;
                    float by = origin.y + 16f + (b / 4) * 9.6f;
                    try
                    {
                        int wallOk = 0;
                        for (int t = -5; t <= 5; t++)
                        {
                            float off = t * 0.64f;
                            Vector3[] wallPos = t == 5
                                ? new Vector3[] { new Vector3(bx + off, by + 3.2f, 0f) }
                                : new Vector3[] { new Vector3(bx + off, by + 3.2f, 0f), new Vector3(bx - 3.2f, by + off, 0f), new Vector3(bx + 3.2f, by + off, 0f) };
                            foreach (Vector3 wp in wallPos)
                            {
                                if (gc.spawnerMain.spawnObjectReal(wp, null, "Bars") != null) wallOk++;
                            }
                            if (t != 0 && t != -5 && t != 5 && gc.spawnerMain.spawnObjectReal(new Vector3(bx + off, by - 3.2f, 0f), null, "Bars") != null) wallOk++;
                        }
                        ObjectReal bDoor = gc.spawnerMain.spawnObjectReal(new Vector3(bx, by - 3.2f, 0f), null, "Door");
                        if (bDoor != null)
                        {
                            Door bd = bDoor as Door;
                            if (bd != null) SetupDebugDoor(gc, bd, true);
                            spawnedObjects.Add(bDoor);
                        }
                        ObjectReal bObj = gc.spawnerMain.spawnObjectReal(new Vector3(bx - 1.6f, by + 1.6f, 0f), null, buildingObjects[b]);
                        if (bObj != null) spawnedObjects.Add(bObj);
                        Agent bNpc = gc.spawnerMain.SpawnAgent(new Vector3(bx + 1.6f, by, 0f), null, buildingNpcs[b]);
                        if (bNpc != null)
                        {
                            DebugRoomFrozen[bNpc.agentID] = bNpc.agentName;
                            DebugRoomAgents[bNpc.agentID] = bNpc.agentName;
                            FreezeDebugRoomAgent(bNpc);
                            spawnedAgents.Add(bNpc);
                            agentOk++;
                        }
                        buildingOk++;
                        LogHyper("DEBUGROOM", "building " + buildingTypes[b] + " shell center=" + bx + "," + by + " walls=" + wallOk + "/43 door=" + (bDoor != null ? ShortIds.Label(bDoor.objectName, bDoor.GetInstanceID()) : "null") + " interior=" + buildingObjects[b] + " npc=" + buildingNpcs[b]);
                    }
                    catch (Exception ex) { LogError("DEBUGROOM", ex, "spawn building " + buildingTypes[b]); }
                }
                DebugRoomSpawned = true;
                player.movement.Teleport(new Vector3(origin.x, origin.y - 1.6f, 0f));
                StartCoroutine(DebugRoomKeys(spawnedAgents, spawnedObjects));
                LogHyper("DEBUGROOM", "spawned objects=" + objectOk + "/24 agents=" + agentOk + "/32 buildings=" + buildingOk + "/12 spacing=3.2 origin=" + origin + " level=" + DebugRoomLevel);
                StatusLine = "Debug room: " + objectOk + " objects, " + agentOk + " NPCs, " + buildingOk + " buildings. F9 returns here.";
            }
            catch (Exception ex) { LogError("DEBUGROOM", ex, "SpawnDebugRoom"); }
        }

        private static void FillDebugSafe(ObjectReal safe)
        {
            string[] poolNames = { "Money", "SignedBaseball", "Cologne", "Laptop", "HardDrive", "CircuitBoard", "Grenade", "FirstAidKit" };
            int[] poolMin = { 40, 1, 1, 1, 1, 1, 1, 1 };
            int[] poolMax = { 150, 1, 1, 1, 1, 2, 2, 1 };
            FillDebugContainer(safe, "safe", poolNames, poolMin, poolMax);
        }

        private IEnumerator DebugRoomKeys(List<Agent> agents, List<ObjectReal> objects)
        {
            GameController keysGc = GameController.gameController;
            string keysLevel = keysGc != null ? DebugRoomLevelKey(keysGc) : "";
            yield return new WaitForSeconds(1f);
            GameController keysGcAfter = GameController.gameController;
            string keysLevelAfter = keysGcAfter != null ? DebugRoomLevelKey(keysGcAfter) : "";
            if (keysLevel != keysLevelAfter)
            {
                LogHyper("DEBUGROOM", "keys/fill aborted, floor changed during wait " + keysLevel + " -> " + keysLevelAfter);
                yield break;
            }
            foreach (ObjectReal container in objects)
            {
                try
                {
                    if (container == null || container.destroyed) continue;
                    if (container is ChestBasic) FillDebugChest(container);
                    else if (container is TrashCan) FillDebugTrash(container);
                    else if (container is Safe) FillDebugSafe(container);
                }
                catch (Exception ex) { LogError("DEBUGROOM", ex, "deferred container fill"); }
            }
            List<int> doorChunks = new List<int>();
            List<int> safeChunks = new List<int>();
            foreach (ObjectReal obj in objects)
            {
                if (obj == null) continue;
                if (obj is Door && !doorChunks.Contains(obj.startingChunk)) doorChunks.Add(obj.startingChunk);
                if (obj is Safe && !safeChunks.Contains(obj.startingChunk)) safeChunks.Add(obj.startingChunk);
            }
            foreach (Agent npc in agents)
            {
                try
                {
                    if (npc == null || npc.dead || npc.inventory == null) continue;
                    if (InventoryTotal(npc) == 0) npc.inventory.FillAgent();
                    if (doorChunks.Count > 0)
                    {
                        InvItem key = npc.inventory.AddItem("Key", 1);
                        if (key != null)
                        {
                            foreach (int chunk in doorChunks) if (!key.chunks.Contains(chunk)) key.chunks.Add(chunk);
                            key.specificChunk = doorChunks[0];
                        }
                    }
                    foreach (int chunk in safeChunks)
                    {
                        InvItem combo = npc.inventory.AddItem("SafeCombination", 1);
                        if (combo != null)
                        {
                            combo.specificChunk = chunk;
                            if (!combo.chunks.Contains(chunk)) combo.chunks.Add(chunk);
                        }
                    }
                    if (DebugRoomFrozen.ContainsKey(npc.agentID)) FreezeDebugRoomAgent(npc);
                    LogHyper("DEBUGROOM", "keys given npc=" + npc.agentName + "/" + npc.agentID + " doorChunks=[" + string.Join(",", doorChunks.ConvertAll(c => c.ToString()).ToArray()) + "] safeChunks=[" + string.Join(",", safeChunks.ConvertAll(c => c.ToString()).ToArray()) + "] inventory{" + InventoryState(npc) + "}");
                }
                catch (Exception ex) { LogError("DEBUGROOM", ex, "DebugRoomKeys " + (npc != null ? npc.agentName : "null")); }
            }
        }

        public void OpenChat(Agent agent)
        {
            LogHyper("CHAT", "OpenChat begin previousChat=" + AgentState(ChatAgent) + " newAgent=" + AgentState(agent) + " receiveEnabledBefore=" + ReceiveEnabled + " receiveAgentId=" + ReceiveAgentId);
            if (ReceiveEnabled && agent != null && ReceiveAgentId != agent.agentID) { ReceiveEnabled = false; ReceiveAgentId = -1; ReceiveAmount = 0; }
            ChatAgent = agent;
            agent.tempDontMove = true;
            ChatSheet = GetOrCreateSheet(agent);
            agent.agentRealName = ChatSheet.ClassName + " (" + ChatSheet.Name + " " + (ChatSheet.Gender == "female" ? "\u2640" : "\u2642") + ")";
            if (ChatSheet.Gender == "female" && agent.agentHitboxScript != null)
            {
                agent.agentHitboxScript.facialHairType = "None";
                if (agent.agentHitboxScript.facialHair != null) agent.agentHitboxScript.facialHair.gameObject.SetActive(false);
                if (agent.agentHitboxScript.facialHairWB != null) agent.agentHitboxScript.facialHairWB.gameObject.SetActive(false);
            }
            InputText = "";
            Waiting = false;
            StatusLine = "";
            Agent player = GameController.gameController.playerAgent;
            PlayerHealthAtOpen = player != null ? player.health : 100f;
            if (player != null && player.agentHitboxScript != null && !string.IsNullOrEmpty(player.agentHitboxScript.facialHairType) && player.agentHitboxScript.facialHairType != "None")
            {
                SessionPlayerGender = "male";
            }
            else if (PlayerGender.Value == "male" || PlayerGender.Value == "female")
            {
                SessionPlayerGender = PlayerGender.Value;
            }
            else
            {
                SessionPlayerGender = "male";
            }
            LogHyper("CHAT", "OpenChat done sheet{" + SheetState(ChatSheet) + "} playerGender=" + SessionPlayerGender + " playerHealthAtOpen=" + F(PlayerHealthAtOpen) + " npc=" + AgentState(ChatAgent) + " player=" + AgentState(player));
            LogNearbySnapshot("CHAT-OPEN", ChatAgent);
            ShowPlayerBox();
        }

        public void ShowPlayerBox()
        {
            try
            {
                Agent player = GameController.gameController.playerAgent;
                if (player != null) player.Say(InputText.Length > 0 ? InputText : " ");
            }
            catch (Exception ex) { LogWarning("ShowPlayerBox failed: " + ex.Message); LogError("CHAT", ex, "ShowPlayerBox"); }
        }

        public void CloseChat(string reason = "unspecified")
        {
            LogHyper("CHAT", "CloseChat reason=" + Esc(reason) + " waiting=" + Waiting + " input=" + Esc(InputText) + " receiveEnabledBefore=" + ReceiveEnabled + " receiveAgentId=" + ReceiveAgentId + " sheet{" + SheetState(ChatSheet) + "} npc=" + AgentState(ChatAgent));
            Agent closingAgent = ChatAgent;
            if (closingAgent != null)
            {
                closingAgent.tempDontMove = DebugRoomFrozen.ContainsKey(closingAgent.agentID);
                Agent closingPlayer = GameController.gameController != null ? GameController.gameController.playerAgent : null;
                if (closingPlayer != null && (closingAgent.interactingAgent == closingPlayer || closingAgent.interactingAgent == null))
                {
                    closingAgent.interactingAgent = null;
                    closingAgent.someoneInteracting = false;
                    LogHyper("CHAT", "CloseChat cleared stale interactingAgent npc=" + closingAgent.agentName + "/" + closingAgent.agentID);
                }
            }
            ChatAgent = null;
            ChatSheet = null;
            Waiting = false;
            ShowLog = false;
            try
            {
                GameController gc = GameController.gameController;
                if (gc != null && gc.playerAgent != null) gc.playerAgent.Say("");
            }
            catch (Exception ex) { LogError("CHAT", ex, "CloseChat clearing player bubble"); }
            LogHyper("CHAT", "CloseChat done receiveEnabled=" + ReceiveEnabled + " receiveAgentId=" + ReceiveAgentId);
            if (reason != "GiveItem pressed") StartCoroutine(RestoreInteractionAfterChat(closingAgent));
        }

        private IEnumerator RestoreInteractionAfterChat(Agent closingAgent)
        {
            yield return null;
            yield return null;
            try
            {
                Agent player = GameController.gameController != null ? GameController.gameController.playerAgent : null;
                if (player != null && player.interactionHelper != null && ChatAgent == null && player.interactingAgent == null && !player.interactionHelper.clientInteracting)
                {
                    player.interactionHelper.interactionObject = null;
                    player.interactionHelper.interactionAgent = null;
                    player.interactionHelper.interactionObjectReal = null;
                    player.interactionHelper.interactionItem = null;
                    player.interactionHelper.clientInteracting = false;
                    player.interactionHelper.interactingFar = false;
                    player.interactionHelper.interactingCounter = false;
                    if (player.interactionHelper.boxCollider2D != null) player.interactionHelper.boxCollider2D.size = new Vector2(0.98f, 0.98f);
                    player.StartCoroutine(player.interactionHelper.RefreshMe());
                    LogHyper("CHAT", "interaction refresh restored after close npc=" + (closingAgent != null ? closingAgent.agentName + "/" + closingAgent.agentID : "none") + " triggerCount=" + player.interactionHelper.TriggerList.Count);
                }
            }
            catch (Exception ex) { LogError("CHAT", ex, "RestoreInteractionAfterChat"); }
        }

        public static Sheet GetOrCreateSheet(Agent agent)
        {
            Sheet sheet;
            int sheetKey = agent.GetInstanceID();
            if (Sheets.TryGetValue(sheetKey, out sheet))
            {
                if (sheet.ClassName == agent.agentName)
                {
                    return sheet;
                }
                LogHyper("SHEET", "cache class mismatch agentId=" + agent.agentID + " cachedClass=" + sheet.ClassName + " agentClass=" + agent.agentName + " cached{" + SheetState(sheet) + "} agent=" + AgentState(agent));
                Sheets.Remove(sheetKey);
            }
            Sheet loaded = LoadSheet(agent);
            sheet = loaded ?? Personality.Generate(agent);
            Sheets[sheetKey] = sheet;
            if (loaded != null && Personality.MigrateVoiceHook(sheet)) { try { SaveSheets(); } catch { } }
            LogHyper("SHEET", "created source=" + (loaded != null ? "disk" : "generated") + " sheet{" + SheetState(sheet) + "} agent=" + AgentState(agent) + " cachedSheets=" + Sheets.Count);
            return sheet;
        }

        private static string SheetPath()
        {
            return System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "SorLlmNpc-sheets.txt");
        }

        public static void LogTask(string verb, bool ok, string reason)
        {
            try
            {
                Instance.LogInfo("Task verb=" + verb + " ok=" + ok + " reason=" + reason);
            }
            catch { }
        }


        public static bool VerboseEnabled()
        {
            return VerboseLogging == null || VerboseLogging.Value;
        }

        public static string Esc(string value)
        {
            if (value == null) return "<null>";
            return value.Replace("\\", "\\\\").Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t");
        }

        public static string F(float value)
        {
            return value.ToString("0.00");
        }

        public static void LogHyper(string category, string message)
        {
            if (!VerboseEnabled() || Instance == null) return;
            try { Instance.Logger.LogInfo("[HYPER t=" + F(Time.time) + " frame=" + Time.frameCount + " " + category + "] " + message); }
            catch { }
        }

        public static void LogHyperBlock(string category, string title, string body)
        {
            if (!VerboseEnabled() || Instance == null) return;
            try
            {
                string safeBody = body ?? "<null>";
                Instance.Logger.LogInfo("[HYPER t=" + F(Time.time) + " frame=" + Time.frameCount + " " + category + "] BEGIN " + title + " chars=" + safeBody.Length + " lines=" + safeBody.Split('\n').Length + "\n" + safeBody + "\n[HYPER " + category + "] END " + title);
            }
            catch { }
        }

        public static void LogError(string category, Exception ex, string context)
        {
            if (Instance == null) return;
            try { Instance.Logger.LogWarning("[HYPER-ERROR t=" + F(Time.time) + " frame=" + Time.frameCount + " " + category + "] context=" + Esc(context) + " exception=" + (ex != null ? ex.ToString() : "<null>")); }
            catch { }
        }

        public static bool IsDurabilityItem(InvItem item)
        {
            return item != null && (item.isWeapon || item.weaponCode != weaponType.None || item.isArmor || item.isArmorHead || item.hasCharges || item.rechargeAmount != 0 || !string.IsNullOrEmpty(item.armorDepletionType) || !item.stackable);
        }

        public static string ItemCountLabel(InvItem item)
        {
            if (item == null) return "";
            return IsDurabilityItem(item) ? item.invItemName : item.invItemName + " x" + item.invItemCount;
        }

        public static string InventoryState(Agent agent)
        {
            if (agent == null) return "<null agent>";
            try
            {
                List<string> parts = new List<string>();
                int total = 0;
                foreach (InvItem item in agent.inventory.InvItemList)
            {
                if (item == null || string.IsNullOrEmpty(item.invItemName) || item.invItemCount <= 0) continue;
                parts.Add(ItemCountLabel(item));
                    total += IsDurabilityItem(item) ? 1 : item.invItemCount;
                }
                string weapon = agent.inventory.equippedWeapon != null ? agent.inventory.equippedWeapon.invItemName : "none";
                return "total=" + total + " weapon=" + weapon + " items=[" + string.Join(", ", parts.ToArray()) + "]";
            }
            catch (Exception ex) { return "<inventory error " + ex.Message + ">"; }
        }

        public static string GoalsState(Agent agent)
        {
            if (agent == null || agent.brain == null || agent.brain.Goals == null) return "<no brain/goals>";
            try
            {
                List<string> parts = new List<string>();
                foreach (Goal goal in agent.brain.Goals) parts.Add(GoalState(goal, 0));
                return "count=" + parts.Count + " [" + string.Join(" | ", parts.ToArray()) + "]";
            }
            catch (Exception ex) { return "<goals error " + ex.Message + ">"; }
        }

        private static string GoalState(Goal goal, int depth)
        {
            if (goal == null) return "<null goal>";
            string text = goal.GetType().Name + "(name=" + goal.goalName + " code=" + goal.goalCode + " state=" + goal.goalState + "/" + goal.goalStateCode + " base=" + goal.baseGoal;
            if (depth < 3 && goal.SubGoals != null && goal.SubGoals.Count > 0)
            {
                List<string> subs = new List<string>();
                foreach (Goal sub in goal.SubGoals) subs.Add(GoalState(sub, depth + 1));
                text += " subs=[" + string.Join(" | ", subs.ToArray()) + "]";
            }
            return text + ")";
        }

        public static string ObjectState(ObjectReal obj)
        {
            if (obj == null) return "<null object>";
            try
            {
                string extra = "";
                Door door = obj as Door;
                if (door != null) extra = " locked=" + door.locked + " noEntryCleared=" + door.noEntryCleared + " canComeIn=" + door.canComeIn;
                return obj.objectName + " (" + obj.GetInstanceID() + ") pos=" + obj.tr.position + " destroyed=" + obj.destroyed + " active=" + obj.gameObject.activeInHierarchy + " owner=" + obj.owner + " objectAgent=" + (obj.objectAgent != null ? obj.objectAgent.agentName + "/" + obj.objectAgent.agentID : "none") + extra;
            }
            catch (Exception ex) { return "<object error " + ex.Message + ">"; }
        }

        public static string ItemState(Item item)
        {
            if (item == null) return "<null item>";
            try
            {
                return (item.invItem != null ? item.invItem.invItemName + " x" + item.invItem.invItemCount : "<no invItem>") + " (" + item.GetInstanceID() + ") pos=" + item.tr.position + " active=" + item.gameObject.activeInHierarchy;
            }
            catch (Exception ex) { return "<item error " + ex.Message + ">"; }
        }

        public static string AgentState(Agent agent)
        {
            if (agent == null) return "<null agent>";
            try
            {
                Agent player = GameController.gameController != null ? GameController.gameController.playerAgent : null;
                string relToPlayer = "n/a";
                if (player != null && agent != player)
                {
                    try { relToPlayer = agent.relationships.GetRel(player); } catch (Exception ex) { relToPlayer = "<rel error " + ex.Message + ">"; }
                }
                float distToPlayer = player != null && agent.tr != null && player.tr != null ? Vector2.Distance(agent.tr.position, player.tr.position) : -1f;
                return "id=" + agent.agentID + " class=" + agent.agentName + " realName=" + Esc(agent.agentRealName) + " isPlayer=" + agent.isPlayer + " dead=" + agent.dead + " health=" + F(agent.health) + "/" + F(agent.healthMax) + " pos=" + agent.tr.position + " distToPlayer=" + F(distToPlayer) + " relToPlayer=" + relToPlayer + " job=" + Esc(agent.job) + " jobCode=" + agent.jobCode + " jobBig=" + Esc(agent.jobBig) + " defaultGoal=" + Esc(agent.defaultGoal) + " previousDefaultGoal=" + Esc(agent.previousDefaultGoal) + " agentActive=" + agent.agentActive + " tempDontMove=" + agent.tempDontMove + " assignedPos=" + agent.assignedPos + " assignedObject=" + ObjectState(agent.assignedObject) + " assignedAgent=" + (agent.assignedAgent != null ? agent.assignedAgent.agentName + "/" + agent.assignedAgent.agentID : "none") + " opponent=" + (agent.opponent != null ? agent.opponent.agentName + "/" + agent.opponent.agentID + " dead=" + agent.opponent.dead : "none") + " opponentID=" + agent.opponentID + " goGettingTarget=" + ItemState(agent.goGettingTarget) + " ownerID=" + agent.ownerID + " slaveOwners=" + (agent.slaveOwners != null ? agent.slaveOwners.Count : -1) + " slavesOwned=" + (agent.slavesOwned != null ? agent.slavesOwned.Count : -1) + " enslavedByPlayer=" + agent.enslavedByPlayer + " inventory{" + InventoryState(agent) + "} goals{" + GoalsState(agent) + "}";
            }
            catch (Exception ex) { return "<agent state error " + ex.ToString() + ">"; }
        }

        public static string SheetState(Sheet sheet)
        {
            if (sheet == null) return "<null sheet>";
            return "agentId=" + sheet.AgentId + " class=" + sheet.ClassName + " name=" + sheet.Name + " gender=" + sheet.Gender + " traits=[" + string.Join(", ", sheet.Traits.ToArray()) + "] likes=[" + string.Join(", ", sheet.Likes.ToArray()) + "] dislikes=[" + string.Join(", ", sheet.Dislikes.ToArray()) + "] stubbornness=" + sheet.Charisma + " morals=" + sheet.Morals + " rel=" + sheet.Rel + " relTag=" + RelTag(sheet.Rel) + " failCount=" + sheet.FailCount + " historyCount=" + sheet.History.Count;
        }

        public static string ParsedState(ParsedReply parsed)
        {
            if (parsed == null) return "<null parsed>";
            return "reply=" + Esc(parsed.Reply) + " verb=" + Esc(parsed.Verb) + " target=" + Esc(parsed.Target) + " amount=" + parsed.Amount + " amountRaw=" + parsed.AmountRaw + " amountSet=" + parsed.AmountSet + " relChange=" + parsed.RelChange;
        }

        public static void LogNearbySnapshot(string category, Agent npc)
        {
            if (!VerboseEnabled() || npc == null) return;
            try
            {
                GameController gc = GameController.gameController;
                List<KeyValuePair<float, string>> people = new List<KeyValuePair<float, string>>();
                int peopleScanned = 0;
                foreach (Agent other in gc.agentList)
                {
                    peopleScanned++;
                    if (other == null || other == npc) continue;
                    float dist = Vector2.Distance(npc.tr.position, other.tr.position);
                    if (dist > 25f) continue;
                    people.Add(new KeyValuePair<float, string>(dist, other.agentName + " (" + Esc(other.agentRealName) + ") id=" + other.agentID + " isPlayer=" + other.isPlayer + " dead=" + other.dead + " health=" + F(other.health) + " job=" + Esc(other.job) + " pos=" + other.tr.position + " dist=" + F(dist)));
                }
                people.Sort((a, b) => a.Key.CompareTo(b.Key));
                List<string> peopleParts = new List<string>();
                for (int i = 0; i < people.Count && i < 40; i++) peopleParts.Add(people[i].Value);
                LogHyper(category, "NEARBY-PEOPLE scanned=" + peopleScanned + " within25m=" + people.Count + " shown=" + peopleParts.Count + " [" + string.Join(" | ", peopleParts.ToArray()) + "]");

                List<KeyValuePair<float, string>> objects = new List<KeyValuePair<float, string>>();
                int objectsScanned = 0;
                int objectsExcluded = 0;
                foreach (ObjectReal obj in gc.objectRealList)
                {
                    objectsScanned++;
                    if (obj == null || string.IsNullOrEmpty(obj.objectName)) { objectsExcluded++; continue; }
                    string low = obj.objectName.ToLowerInvariant();
                    if (low == "wall" || low == "floor") { objectsExcluded++; continue; }
                    float dist = Vector2.Distance(npc.tr.position, obj.tr.position);
                    if (dist > 25f) continue;
                    objects.Add(new KeyValuePair<float, string>(dist, ObjectState(obj) + " dist=" + F(dist)));
                }
                objects.Sort((a, b) => a.Key.CompareTo(b.Key));
                List<string> objectParts = new List<string>();
                for (int i = 0; i < objects.Count && i < 60; i++) objectParts.Add(objects[i].Value);
                LogHyper(category, "NEARBY-OBJECTS scanned=" + objectsScanned + " excluded=" + objectsExcluded + " within25m=" + objects.Count + " shown=" + objectParts.Count + " [" + string.Join(" | ", objectParts.ToArray()) + "]");

                List<KeyValuePair<float, string>> floor = new List<KeyValuePair<float, string>>();
                int floorScanned = 0;
                foreach (Item item in gc.itemList)
                {
                    floorScanned++;
                    if (item == null || item.invItem == null) continue;
                    float dist = Vector2.Distance(npc.tr.position, item.tr.position);
                    if (dist > 25f) continue;
                    floor.Add(new KeyValuePair<float, string>(dist, ItemState(item) + " dist=" + F(dist)));
                }
                floor.Sort((a, b) => a.Key.CompareTo(b.Key));
                List<string> floorParts = new List<string>();
                for (int i = 0; i < floor.Count && i < 40; i++) floorParts.Add(floor[i].Value);
                LogHyper(category, "NEARBY-FLOOR scanned=" + floorScanned + " within25m=" + floor.Count + " shown=" + floorParts.Count + " [" + string.Join(" | ", floorParts.ToArray()) + "]");
            }
            catch (Exception ex) { LogError(category, ex, "nearby snapshot"); }
        }

        public static void SaveSheets()
        {
            try
            {
                List<string> lines = new List<string>();
                try
                {
                    string existingPath = SheetPath();
                    if (System.IO.File.Exists(existingPath))
                    {
                        bool keepBlock = false;
                        foreach (string existingLine in System.IO.File.ReadAllLines(existingPath))
                        {
                            if (existingLine.StartsWith("SHEET|"))
                            {
                                string[] ep = existingLine.Split('|');
                                keepBlock = ep.Length >= 3;
                                if (keepBlock)
                                {
                                    foreach (Sheet mem in Sheets.Values)
                                    {
                                        if (mem.ClassName == ep[1] && mem.Name == ep[2]) { keepBlock = false; break; }
                                    }
                                }
                            }
                            if (keepBlock) lines.Add(existingLine);
                        }
                    }
                }
                catch (Exception ex) { LogError("SHEET", ex, "SaveSheets preserving disk sheets"); }
                foreach (Sheet sh in Sheets.Values)
                {
                    lines.Add("SHEET|" + sh.ClassName + "|" + sh.Name + "|" + sh.Gender + "|" + string.Join(",", sh.Traits.ToArray()) + "|" + string.Join(",", sh.Likes.ToArray()) + "|" + string.Join(",", sh.Dislikes.ToArray()) + "|" + sh.Charisma + "|" + sh.Morals + "|" + sh.Rel + "|" + (sh.Voice ?? "").Replace("\r", " ").Replace("|", "/") + "|" + (sh.Hook ?? "").Replace("\r", " ").Replace("|", "/"));
                    foreach (string h in sh.History) lines.Add("HIST|" + h.Replace("\n", " ").Replace("\r", " ").Replace("|", "/"));
                }
                System.IO.File.WriteAllLines(SheetPath(), lines.ToArray());
                LogHyper("SHEET", "SaveSheets path=" + SheetPath() + " sheets=" + Sheets.Count + " lines=" + lines.Count);
            }
            catch (Exception ex) { Instance.LogWarning("SaveSheets failed: " + ex.Message); LogError("SHEET", ex, "SaveSheets"); }
        }

        private static Sheet LoadSheet(Agent agent)
        {
            try
            {
                string path = SheetPath();
                if (!System.IO.File.Exists(path)) { LogHyper("SHEET", "LoadSheet no file path=" + path + " agent=" + AgentState(agent)); return null; }
                Sheet current = null;
                Sheet found = null;
                foreach (string line in System.IO.File.ReadAllLines(path))
                {
                    if (line.StartsWith("SHEET|"))
                    {
                        string[] p = line.Split('|');
                        if (p.Length < 10) { current = null; continue; }
                        current = new Sheet();
                        current.ClassName = p[1]; current.Name = p[2]; current.Gender = p[3];
                        current.Traits = new List<string>(p[4].Split(','));
                        current.Likes = new List<string>(p[5].Split(','));
                        current.Dislikes = new List<string>(p[6].Split(','));
                        int.TryParse(p[7], out current.Charisma);
                        int.TryParse(p[8], out current.Morals);
                        int.TryParse(p[9], out current.Rel);
                        if (p.Length > 10) current.Voice = p[10];
                        if (p.Length > 11) current.Hook = p[11];
                        current.AgentId = agent.agentID;
                        if (current.ClassName == agent.agentName && (current.Name == agent.agentRealName || (agent.agentRealName != null && (agent.agentRealName.Contains("(" + current.Name + " ") || agent.agentRealName.Contains("(" + current.Name + ")"))))) found = current;
                    }
                    else if (line.StartsWith("HIST|") && current != null && current == found)
                    {
                        current.History.Add(line.Substring(5));
                    }
                }
                LogHyper("SHEET", "LoadSheet path=" + path + " found=" + (found != null) + " agentClass=" + agent.agentName + " agentRealName=" + Esc(agent.agentRealName) + (found != null ? " sheet{" + SheetState(found) + "}" : ""));
                return found;
            }
            catch (Exception ex) { LogError("SHEET", ex, "LoadSheet"); return null; }
        }



        private void OnGUI()
        {

            if (ShowDebug)
            {
                DrawDebug();
            }
            if (ShowLog && (ChatAgent == null || ChatSheet == null))
            {
                List<string> all = new List<string>();
                foreach (Sheet sh in Sheets.Values)
                {
                    all.Add("== " + sh.ClassName + " (" + sh.Name + ") ==");
                    all.AddRange(sh.History);
                }
                DrawLogOverlay("Global chat log - ' / F7 to hide", all);
                return;
            }
            if (ChatAgent == null || ChatSheet == null)
            {
                return;
            }
            if (ShowLog)
            {
                DrawLogOverlay(ChatSheet.ClassName + " (" + ChatSheet.Name + " " + (ChatSheet.Gender == "female" ? "\u2640" : "\u2642") + ") - ' / F7 to hide", ChatSheet.History);
            }
        }

        private GUIStyle cachedLogStyle;
        private void DrawLogOverlay(string title, List<string> lines)
        {
            float w = Mathf.Min(520f, Screen.width - 20f);
            float h = Mathf.Min(420f, Screen.height - 20f);
            float x = (Screen.width - w) / 2f;
            float y = (Screen.height - h) / 2f;
            Rect boxRect = new Rect(x, y, w, h);
            GUI.Box(boxRect, title);
            Rect scrollRect = new Rect(x + 10f, y + 28f, w - 20f, h - 40f);
            if (cachedLogStyle == null)
            {
                cachedLogStyle = new GUIStyle(GUI.skin.label);
                cachedLogStyle.fontSize = 16;
                cachedLogStyle.wordWrap = true;
                cachedLogStyle.richText = false;
            }
            GUIStyle logStyle = cachedLogStyle;
            float lineWidth = scrollRect.width - 24f;
            List<string> shown = lines.Count > 0 ? lines : new List<string> { "(no messages yet)" };
            List<float> heights = new List<float>(shown.Count);
            float contentH = 6f;
            foreach (string line in shown)
            {
                float lineH = Mathf.Max(22f, logStyle.CalcHeight(new GUIContent(line ?? ""), lineWidth)) + 4f;
                heights.Add(lineH);
                contentH += lineH;
            }
            contentH = Mathf.Max(scrollRect.height, contentH);
            if (Event.current.type == EventType.ScrollWheel && boxRect.Contains(Event.current.mousePosition))
            {
                ScrollPos.y += Event.current.delta.y * 30f;
                Event.current.Use();
            }
            ScrollPos.x = 0f;
            ScrollPos.y = Mathf.Clamp(ScrollPos.y, 0f, Mathf.Max(0f, contentH - scrollRect.height));
            ScrollPos = GUI.BeginScrollView(scrollRect, ScrollPos, new Rect(0f, 0f, scrollRect.width - 20f, contentH), false, true);
            float lineY = 2f;
            for (int i = 0; i < shown.Count; i++)
            {
                GUI.Label(new Rect(0f, lineY, lineWidth, heights[i] - 4f), shown[i] ?? "", logStyle);
                lineY += heights[i];
            }
            GUI.EndScrollView();
        }

        private void DrawDebug()
        {
            float w = 560f;
            float h = 480f;
            GUI.Box(new Rect(10f, 10f, w, h), "SOR LLM NPC DEBUG (F8)");
            DebugScroll = GUI.BeginScrollView(new Rect(20f, 40f, w - 20f, h - 60f), DebugScroll, new Rect(0f, 0f, w - 40f, 1400f));
            float y = 0f;
            if (ChatSheet != null)
            {
                GUI.Label(new Rect(0f, y, w - 44f, 120f),
                    "NPC: " + ChatSheet.ClassName + " (" + ChatSheet.Name + ") " + ChatSheet.Gender +
                    "\nTraits: " + string.Join(", ", ChatSheet.Traits.ToArray()) +
                    "\nLikes: " + string.Join(", ", ChatSheet.Likes.ToArray()) +
                    "\nDislikes: " + string.Join(", ", ChatSheet.Dislikes.ToArray()) +
                    "\nStubbornness: " + ChatSheet.Charisma + " Morals: " + ChatSheet.Morals + " (" + MoralsTag(ChatSheet.Morals) + ") Rel: " + ChatSheet.Rel +
                    "\nParse fails: " + ChatSheet.FailCount);
                y += 125f;
            }
            GUI.Label(new Rect(0f, y, w - 44f, 22f), "--- LAST PROMPT ---");
            y += 24f;
            GUI.Label(new Rect(0f, y, w - 44f, 600f), LastPrompt);
            y += 610f;
            GUI.Label(new Rect(0f, y, w - 44f, 22f), "--- LAST RAW OUTPUT ---");
            y += 24f;
            GUI.Label(new Rect(0f, y, w - 44f, 300f), LastRaw);
            GUI.EndScrollView();
        }

        private static bool IsPlayerLog(string raw)
        {
            string t = (raw ?? "").Trim().ToLowerInvariant();
            return t == "!log" || (t.StartsWith("!log") && t.Length > 4 && !char.IsLetterOrDigit(t[4]));
        }

        public void SendMessage()
        {
            LogHyper("SEND", "SendMessage called waiting=" + Waiting + " chatAgentNull=" + (ChatAgent == null) + " chatSheetNull=" + (ChatSheet == null) + " rawInput=" + Esc(InputText));
            if ((Waiting && !IsPlayerLog(InputText)) || ChatAgent == null || ChatSheet == null)
            {
                LogHyper("SEND", "SendMessage rejected waiting/chat null");
                return;
            }
            string text = InputText.Trim();
            if (text.Length == 0)
            {
                LogHyper("SEND", "SendMessage rejected empty after trim");
                return;
            }
            LogHyper("SEND", "playerText=" + Esc(text) + " chars=" + text.Length + " debugBang=" + text.StartsWith("!") + " sheet{" + SheetState(ChatSheet) + "} npc=" + AgentState(ChatAgent));
            InputText = "";
            if (DebugMenuEnabled.Value && text.ToLowerInvariant() == "!debugroom")
            {
                LogHyper("DEBUGROOM", "chat command received");
                CloseChat("debugroom");
                SpawnDebugRoom();
                return;
            }
            if (DebugMenuEnabled.Value && (text.ToLowerInvariant().StartsWith("!exec ") || text.ToLowerInvariant().StartsWith("!debug ")))
            {
                string spec = text.Substring(text.IndexOf(' ') + 1).Trim();
                string[] parts = spec.Split(new char[] { ':' }, 2);
                ParsedReply direct = new ParsedReply();
                direct.Reply = "ok";
                direct.Verb = parts[0].Trim().ToLowerInvariant();
                direct.Target = parts.Length > 1 ? parts[1].Trim() : "none";
                direct.Amount = 1;
                string[] amtParts = direct.Target.Split(' ');
                int parsedAmt;
                if (amtParts.Length > 1 && int.TryParse(amtParts[amtParts.Length - 1], out parsedAmt)) { direct.Amount = parsedAmt; direct.AmountRaw = parsedAmt; direct.AmountSet = true; direct.Target = string.Join(" ", amtParts, 0, amtParts.Length - 1); }
                direct.RelChange = 0;
                LogHyper("EXEC-DIRECT", "verb=" + direct.Verb + " target=" + Esc(direct.Target));
                InputText = "";
                Agent execAgent = ChatAgent;
                Sheet execSheet = ChatSheet;
                CloseChat("exec direct");
                int gen = QueueGenerations.ContainsKey(execAgent.agentID) ? QueueGenerations[execAgent.agentID] + 1 : 1;
                QueueGenerations[execAgent.agentID] = gen;
                StartCoroutine(RunQueue(execAgent, execSheet, new List<ParsedReply> { direct }, gen, 0, true));
                return;
            }
            if (DebugMenuEnabled.Value && text.ToLowerInvariant() == "debug")
            {
                LogHyper("SEND", "debug command forcing parse fail path");
                HandleParseFail();
                return;
            }
            if (DebugMenuEnabled.Value && text.ToLowerInvariant() == "debugraw")
            {
                LogHyper("SEND", "debugraw command opening F8 overlay");
                ShowDebug = true;
                StatusLine = "Raw output in debug overlay (F8).";
                return;
            }
            if (IsPlayerLog(text))
            {
                string note = text.Substring(4).Trim().TrimStart(':', '-', ' ').Trim();
                LogHyper("PLAYER-LOG", "note=" + Esc(note) + " npc=" + ChatAgent.agentName + "/" + ChatAgent.agentID + " sheet=" + ChatSheet.ClassName + "/" + ChatSheet.Name + " playerPos=" + (GameController.gameController.playerAgent != null ? GameController.gameController.playerAgent.tr.position.ToString() : "none") + " npcPos=" + ChatAgent.tr.position);
                StatusLine = "Logged.";
                return;
            }
            SentBubble = text;
            SentBubbleUntil = Time.time + 2.5f;
            try { GameController.gameController.audioHandler.PlayMust(GameController.gameController.playerAgent, "DialogueTextCrawl"); } catch (Exception ex) { LogError("SEND", ex, "DialogueTextCrawl audio"); }
            StartCoroutine(HeadBob());
            ChatSheet.History.Add("You: " + text);
            TrimHistory(ChatSheet);
            SaveSheets();
            ScrollPos.y = float.MaxValue;
            string lower = text.ToLowerInvariant();
            foreach (string phrase in JailbreakPhrases)
            {
                if (lower.Contains(phrase))
                {
                    LogHyper("JAILBREAK", "matched phrase=" + Esc(phrase) + " playerText=" + Esc(text) + " sheetBefore{" + SheetState(ChatSheet) + "} npcBefore=" + AgentState(ChatAgent));
                    ApplyRel(ChatAgent, ChatSheet, -10);
                    ChatSheet.History.Add(ChatSheet.Name + ": what the hell is wrong with you");
                    ShowNpcLine(ChatAgent, "what the hell is wrong with you");
                    SetHostile(ChatAgent);
                    StatusLine = "Jailbreak attempt. Instant hostile.";
                    SaveSheets();
                    CloseChat("jailbreak");
                    LogHyper("JAILBREAK", "hostile applied sheetAfter{" + SheetState(ChatSheet) + "} npcAfter=" + AgentState(ChatAgent));
                    return;
                }
            }
            StartCoroutine(AskModel(text, 0));
        }

        private static readonly HashSet<string> SimilarityStopwords = new HashSet<string> { "the", "a", "an", "i", "you", "it", "is", "to", "of", "and", "or", "that", "this", "for", "on", "in", "my", "your", "me", "we", "are", "was", "be", "do", "got", "yeah", "fine", "deal", "okay", "ok" };
        private static double ReplySimilarity(string a, string b)
        {
            HashSet<string> wa = new HashSet<string>();
            HashSet<string> wb = new HashSet<string>();
            foreach (string w in (a ?? "").ToLowerInvariant().Split(new char[] { ' ', '.', ',', '!', '?', '\'', '"' }, StringSplitOptions.RemoveEmptyEntries)) if (!SimilarityStopwords.Contains(w)) wa.Add(w);
            foreach (string w in (b ?? "").ToLowerInvariant().Split(new char[] { ' ', '.', ',', '!', '?', '\'', '"' }, StringSplitOptions.RemoveEmptyEntries)) if (!SimilarityStopwords.Contains(w)) wb.Add(w);
            if (wa.Count < 5 || wb.Count < 5) return 0;
            int shared = 0;
            foreach (string w in wa) if (wb.Contains(w)) shared++;
            return (double)shared / Math.Max(wa.Count, wb.Count);
        }

        private IEnumerator AskModel(string playerText, int attempt, string retryHint = "")
        {
            Agent askAgent = ChatAgent;
            Sheet askSheet = ChatSheet;
            Waiting = true;
            float askStartedAt = Time.time;
            LogInfo("AskModel provider=" + Provider.Value + " model=" + OpenRouterModel.Value + " keylen=" + (OpenRouterKey.Value != null ? OpenRouterKey.Value.Length : 0));
            LogHyper("ASK", "begin attempt=" + attempt + " playerText=" + Esc(playerText) + " provider=" + Provider.Value + " openRouterModel=" + OpenRouterModel.Value + " ollamaModel=" + ModelName.Value + " keylen=" + (OpenRouterKey.Value != null ? OpenRouterKey.Value.Length : 0) + " sheet{" + SheetState(ChatSheet) + "} npc=" + AgentState(ChatAgent));
            LogNearbySnapshot("ASK-NEARBY", ChatAgent);
            string prompt = PromptBuilder.Build(ChatAgent, ChatSheet, playerText, retryHint);
            LastPrompt = prompt;
            LogHyperBlock("PROMPT", "prompt attempt=" + attempt + " npc=" + (ChatSheet != null ? ChatSheet.ClassName + "/" + ChatSheet.Name : "null"), prompt);
            string raw = null;
            string error = null;
            if (Provider.Value.ToLowerInvariant() == "openrouter")
            {
                string body = "{\"model\":\"" + OllamaClient.JsonEscape(OpenRouterModel.Value) + "\",\"max_tokens\":200,\"temperature\":0.85,\"frequency_penalty\":0.15,\"presence_penalty\":0.1,\"reasoning\":{\"enabled\":false}," +
                    "\"messages\":[{\"role\":\"user\",\"content\":\"" + OllamaClient.JsonEscape(prompt) + "\"}]}";
                using (UnityWebRequest req = new UnityWebRequest("https://openrouter.ai/api/v1/chat/completions", "POST"))
                {
                    req.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(body));
                    req.downloadHandler = new DownloadHandlerBuffer();
                    req.SetRequestHeader("Content-Type", "application/json");
                    req.SetRequestHeader("Authorization", "Bearer " + OpenRouterKey.Value);
                    req.timeout = 20;
                    LogInfo("Sending OpenRouter request");
                    LogHyper("OPENROUTER", "request model=" + OpenRouterModel.Value + " bodyChars=" + body.Length + " promptChars=" + prompt.Length + " timeoutSec=" + req.timeout + " keylen=" + (OpenRouterKey.Value != null ? OpenRouterKey.Value.Length : 0));
                    yield return req.SendWebRequest();
                    LogInfo("OpenRouter done result=" + req.result + " error=" + req.error);
                    LogHyper("OPENROUTER", "response result=" + req.result + " responseCode=" + req.responseCode + " error=" + Esc(req.error) + " elapsedSec=" + F(Time.time - askStartedAt) + " responseChars=" + (req.downloadHandler.text != null ? req.downloadHandler.text.Length : 0));
                    LogHyperBlock("OPENROUTER-RESPONSE", "full response attempt=" + attempt, req.downloadHandler.text);
                    if (req.result != UnityWebRequest.Result.Success)
                    {
                        error = req.error + " " + req.downloadHandler.text;
                    }
                    else
                    {
                        LogInfo("OpenRouter raw: " + req.downloadHandler.text.Substring(0, Mathf.Min(500, req.downloadHandler.text.Length)));
                        raw = OllamaClient.ExtractContent(req.downloadHandler.text);
                        LogHyper("OPENROUTER", "extracted content null=" + (raw == null) + " chars=" + (raw != null ? raw.Length : 0));
                    }
                }
            }
            else
            {
                LogHyper("OLLAMA", "request url=" + OllamaUrl.Value + " model=" + ModelName.Value + " promptChars=" + prompt.Length);
                Thread thread = new Thread(() =>
                {
                    try { raw = OllamaClient.Chat(OllamaUrl.Value, ModelName.Value, prompt); }
                    catch (Exception ex) { error = ex.ToString(); }
                });
                thread.IsBackground = true;
                thread.Start();
                while (thread.IsAlive) { yield return null; }
            }
            LogHyper("ASK", "model returned attempt=" + attempt + " elapsedSec=" + F(Time.time - askStartedAt) + " chatAgentNull=" + (ChatAgent == null) + " rawNull=" + (raw == null) + " rawChars=" + (raw != null ? raw.Length : 0) + " error=" + Esc(error));
            if (raw != null) LogHyperBlock("RAW", "model raw attempt=" + attempt, raw);
            if (ChatAgent == null || ChatAgent != askAgent || ChatSheet != askSheet)
            {
                LogHyper("ASK", "discarding model result, chat closed or switched while waiting attempt=" + attempt + " askAgentId=" + (askAgent != null ? askAgent.agentID : -1) + " chatAgentId=" + (ChatAgent != null ? ChatAgent.agentID : -1));
                yield break;
            }
            Waiting = false;
            if (error != null || raw == null)
            {
                LogHyper("ASK", "model error path status will show error=" + Esc(error) + " rawNull=" + (raw == null));
                StatusLine = (Provider.Value.ToLowerInvariant() == "openrouter" ? "OpenRouter error: " : "Ollama unreachable. Is it running? (") + (error ?? "no response") + (Provider.Value.ToLowerInvariant() == "openrouter" ? "" : ")");
                yield break;
            }
            LastRaw = raw;
            ParsedReply parsed = ReplyParser.Parse(raw);
            LogHyper("PARSED", "attempt=" + attempt + " parsedNull=" + (parsed == null) + " parsed{" + ParsedState(parsed) + "}");
            if (parsed == null)
            {
                LogHyper("PARSE-FAIL", "attempt=" + attempt + " willRetry=" + (attempt < 2));
                if (attempt < 2)
                {
                    StartCoroutine(AskModel(playerText, attempt + 1));
                }
                else
                {
                    HandleParseFail();
                }
                yield break;
            }
            int repeatCount = 0;
            bool nearRepeat = false;
            int npcLinesSeen = 0;
            for (int hi = ChatSheet.History.Count - 1; hi >= 0 && npcLinesSeen < 3; hi--)
            {
                string h = ChatSheet.History[hi];
                if (!h.StartsWith(ChatSheet.Name + ": ")) continue;
                npcLinesSeen++;
                string priorLine = h.Substring(ChatSheet.Name.Length + 2);
                if (priorLine == parsed.Reply) repeatCount++;
                else if (ReplySimilarity(priorLine, parsed.Reply) >= 0.6) nearRepeat = true;
            }
            LogHyper("REPEAT", "reply=" + Esc(parsed.Reply) + " repeatCountInHistory=" + repeatCount + " historyCount=" + ChatSheet.History.Count + " attempt=" + attempt);
            if (repeatCount >= 2)
            {
                LogHyper("REPEAT", "third repeat ERROR shutdown");
                ShowNpcLine(ChatAgent, "They start twitching robotically. \"ERROR\" They shut down robotically");
                CloseChat("repeat ERROR shutdown");
                yield break;
            }
            if ((repeatCount >= 1 || nearRepeat) && attempt < 2)
            {
                LogHyper("REPEAT", "near-duplicate retry nearRepeat=" + nearRepeat + " attempt=" + attempt);
                StartCoroutine(AskModel(playerText, attempt + 1, "answer fresh, in your own voice, do not reuse your last line or its shape"));
                yield break;
            }
            ChatSheet.FailCount = 0;
            ChatSheet.History.Add(ChatSheet.Name + ": " + parsed.Reply);
            TrimHistory(ChatSheet);
            SaveSheets();
            ScrollPos.y = float.MaxValue;
            ShowNpcLine(ChatAgent, parsed.Reply);
            int relChange = parsed.RelChange;
            string[] queue = parsed.Verb.Split('>');
            bool debugBang = playerText.StartsWith("!");
            LogHyper("REL", "parsedRelChange=" + parsed.RelChange + " deferredPostExecution=true debugBang=" + debugBang + " sheetRelBefore=" + ChatSheet.Rel);
            Agent queueAgent = ChatAgent;
            Sheet queueSheet = ChatSheet;
            List<ParsedReply> steps = new List<ParsedReply>();
            for (int qi = 0; qi < queue.Length && qi < 5; qi++)
            {
                ParsedReply step = new ParsedReply();
                step.Reply = parsed.Reply;
                int colon = queue[qi].IndexOf(':');
                step.Verb = (colon >= 0 ? queue[qi].Substring(0, colon) : queue[qi]).Trim().ToLowerInvariant();
                step.Target = colon >= 0 ? queue[qi].Substring(colon + 1).Trim() : parsed.Target;
                step.Amount = qi == 0 ? parsed.Amount : 1;
                step.AmountRaw = qi == 0 ? parsed.AmountRaw : 1;
                step.AmountSet = qi == 0 && parsed.AmountSet;
                int amountColon = step.Target.LastIndexOf(':');
                int stepAmount;
                if (amountColon > 0 && int.TryParse(step.Target.Substring(amountColon + 1).Trim(), out stepAmount))
                {
                    step.Target = step.Target.Substring(0, amountColon).Trim();
                    step.Amount = Mathf.Clamp(stepAmount, 1, 9999);
                    step.AmountRaw = stepAmount;
                    step.AmountSet = true;
                }
                step.RelChange = parsed.RelChange;
                steps.Add(step);
                LogHyper("QUEUE-BUILD", "step " + (qi + 1) + "/" + queue.Length + " rawSegment=" + Esc(queue[qi]) + " parsed{" + ParsedState(step) + "}");
                if (step.Verb == "receive" && qi + 1 < queue.Length)
                {
                    LogTask("receive", false, "queue truncated after receive, chained steps dropped: " + parsed.Verb);
                    break;
                }
                if (step.Verb == "trade" && qi + 1 < queue.Length)
                {
                    LogHyper("TRADE-PENDING", "queue truncated after trade, terminal step, dropped steps=" + (queue.Length - qi - 1) + " dropped=[" + string.Join(">", queue, qi + 1, queue.Length - qi - 1) + "]");
                    LogTask("trade", false, "queue truncated after trade, chained steps dropped: " + parsed.Verb);
                    break;
                }
            }
            parsed.Verb = steps.Count > 0 ? steps[0].Verb : "none";
            LogHyper("QUEUE-BUILD", "final steps=" + steps.Count + " firstVerb=" + parsed.Verb + " npc=" + AgentState(queueAgent));
            int queueGen = QueueGenerations.ContainsKey(queueAgent.agentID) ? QueueGenerations[queueAgent.agentID] + 1 : 1;
            QueueGenerations[queueAgent.agentID] = queueGen;
            StartCoroutine(RunQueue(queueAgent, queueSheet, steps, queueGen, relChange, debugBang));
            bool closeForAction = false;
            foreach (ParsedReply step in steps)
            {
                if (step.Verb != "none" && step.Verb != "befriend")
                {
                    closeForAction = true;
                }
            }
            LogHyper("ASK", "closeForAction=" + closeForAction + " steps=" + steps.Count);
            if (closeForAction)
            {
                CloseChat("action verb queue started");
            }
        }

        public class QueueCheck
        {
            public bool ArrivalOk;
            public string ArrivalReason = "";
            public bool ExecutionOk;
            public string ExecutionReason = "";
            public int InventoryBefore;
            public int GoalsAfterExecute;
            public float PlayerDistanceBefore;
            public bool HasTargetPos;
            public Vector3 TargetPos;
            public ObjectReal TargetObject;
            public int BreakReattacks;
            public int DiscountCountBefore;
            public List<string> DiscountScopeKeys = new List<string>();
            public string DiscountFailReason = "";
            public int HaggleCountBefore;
            public int TradeCountBefore;
            public string InteractStateBefore = "";
            public Agent ReleaseTarget;
            public bool TerminalFailure;
            public Agent AttackVictim;
            public float AttackVictimHealthBefore;
            public PlayfieldObject HackTarget;
            public Agent HackPrevEmployer;
            public Agent HackPrevCommander;
            public Agent ShakedownVictim;
            public bool ShakedownCalled;
            public ObjectReal BreakTarget;
            public Item GrabItem;
            public Vector3 GoPos;
            public bool GoResolved;
            public bool DebugBang;
            public int Generation;
            public Agent PrevCommander;
            public bool CommanderSet;
            public Vector3 StartPos;
            public float LastReassertAt = -10f;
        }

        private class QueueOutcome
        {
            public bool AnySuccess;
            public bool DebugBang;
            public int StepsAttempted;
            public int StepsSucceeded;
            public int StepsFailed;
            public int StepsUnverified;
        }

        private class StateSnapshot
        {
            public int Money;
            public int Inventory;
            public float Health;
            public string Job = "";
            public int EmployerId = -1;
            public int CommanderId = -1;
            public Vector3 Pos;
            public int PlayerMoney;
            public float PlayerHealth;
            public bool TargetLocked;
            public bool TargetDestroyed;
            public bool HasTarget;
            public int DiscountCount;
            public int HaggleCount;
            public int TradeCount;
        }

        private static StateSnapshot CaptureSnapshot(Agent agent, ObjectReal target)
        {
            StateSnapshot snap = new StateSnapshot();
            try
            {
                if (agent != null)
                {
                    snap.Money = PromptBuilder.MoneyOf(agent);
                    snap.Inventory = InventoryTotal(agent);
                    snap.Health = agent.health;
                    snap.Job = agent.job ?? "";
                    snap.EmployerId = agent.employer != null ? agent.employer.agentID : -1;
                    snap.CommanderId = agent.commander != null ? agent.commander.agentID : -1;
                    snap.Pos = agent.tr.position;
                    snap.DiscountCount = 0;
                    foreach (KeyValuePair<string, int> discountEntry in DiscountSetCounts) if (discountEntry.Key.StartsWith(agent.agentID + "|")) snap.DiscountCount += discountEntry.Value;
                    snap.HaggleCount = PriceOverrideSetCounts.ContainsKey(agent.agentID) ? PriceOverrideSetCounts[agent.agentID] : 0;
                    snap.TradeCount = TradeProposalCounts.ContainsKey(agent.agentID) ? TradeProposalCounts[agent.agentID] : 0;
                }
                Agent player = GameController.gameController != null ? GameController.gameController.playerAgent : null;
                if (player != null)
                {
                    snap.PlayerMoney = PromptBuilder.MoneyOf(player);
                    snap.PlayerHealth = player.health;
                }
                if (target != null)
                {
                    snap.HasTarget = true;
                    snap.TargetDestroyed = target.destroyed;
                    Door door = target as Door;
                    Safe safe = target as Safe;
                    if (door != null) snap.TargetLocked = door.locked;
                    else if (safe != null) snap.TargetLocked = safe.locked;
                }
            }
            catch (Exception ex) { LogError("VERIFY", ex, "CaptureSnapshot"); }
            return snap;
        }

        private static string SnapshotText(StateSnapshot snap)
        {
            if (snap == null) return "none";
            return "tradeProposals=" + snap.TradeCount + " money=" + snap.Money + " inv=" + snap.Inventory + " hp=" + F(snap.Health) + " job=" + snap.Job + " employer=" + snap.EmployerId + " commander=" + snap.CommanderId + " pos=" + snap.Pos + " playerMoney=" + snap.PlayerMoney + " playerHp=" + F(snap.PlayerHealth) + (snap.HasTarget ? " targetLocked=" + snap.TargetLocked + " targetDestroyed=" + snap.TargetDestroyed : "");
        }

        private static bool SnapshotChanged(StateSnapshot before, StateSnapshot after, ParsedReply step, QueueCheck check)
        {
            if (before == null || after == null) return false;
            string verb = step != null ? step.Verb : "";
            if (verb == "haggle") return after.HaggleCount > before.HaggleCount;
            if (verb == "discount") return after.DiscountCount > before.DiscountCount;
            if (verb == "trade") return after.TradeCount > before.TradeCount;
            if (verb == "attack" || verb == "hostile") return check != null && check.AttackVictim != null && check.AttackVictim.health < check.AttackVictimHealthBefore - 0.01f;
            if (verb == "gohere" || verb == "ruckus" || verb == "follow" || verb == "follower" || verb == "flee" || verb == "shakedown") return Vector3.Distance(before.Pos, after.Pos) > 0.5f || before.Job != after.Job;
            bool targetChanged = before.HasTarget && after.HasTarget && (before.TargetLocked != after.TargetLocked || before.TargetDestroyed != after.TargetDestroyed);
            if (verb == "unlock" || verb == "lockpick" || verb == "break" || verb == "hack" || verb == "steal" || verb == "interact" || verb == "grab") return targetChanged || before.Inventory != after.Inventory;
            return before.Money != after.Money || before.Inventory != after.Inventory || Math.Abs(before.Health - after.Health) > 0.01f || before.Job != after.Job || before.EmployerId != after.EmployerId || before.CommanderId != after.CommanderId || before.PlayerMoney != after.PlayerMoney || Math.Abs(before.PlayerHealth - after.PlayerHealth) > 0.01f || targetChanged;
        }

        private static string LogStepVerdict(Agent agent, ParsedReply step, int index, int total, QueueCheck check, StateSnapshot before, QueueOutcome outcome, bool countOutcome = true, int attempt = 1)
        {
            StateSnapshot after = CaptureSnapshot(agent, check != null ? check.TargetObject : null);
            bool changed = SnapshotChanged(before, after, step, check);
            bool ok = check != null && check.ArrivalOk && check.ExecutionOk;
            string verdict = ok ? (changed || step.Verb == "none" ? "SUCCESS" : "UNVERIFIED") : "FAIL";
            if (outcome != null && countOutcome)
            {
                outcome.StepsAttempted++;
                if (verdict == "SUCCESS") outcome.StepsSucceeded++;
                else if (verdict == "UNVERIFIED") outcome.StepsUnverified++;
                else outcome.StepsFailed++;
            }
            LogHyper("EXEC-VERIFY", "step=" + (index + 1) + "/" + total + " attempt=" + attempt + " verb=" + step.Verb + " target=" + Esc(step.Target) + " amount=" + step.Amount + " npc=" + (agent != null ? agent.agentName + "/" + agent.agentID : "none") + " verdict=" + verdict + " arrival=" + (check != null && check.ArrivalOk) + " execution=" + (check != null && check.ExecutionOk) + " stateChanged=" + changed + " reason=" + Esc(check != null ? check.ExecutionReason : "") + " before{" + SnapshotText(before) + "} after{" + SnapshotText(after) + "}");
            return verdict;
        }

        private static int InventoryTotal(Agent agent)
        {
            int total = 0;
            try
            {
                foreach (InvItem item in agent.inventory.InvItemList)
                {
                    if (item == null || item.invItemCount <= 0) continue;
                    total += IsDurabilityItem(item) ? 1 : item.invItemCount;
                }
            }
            catch (Exception ex) { LogError("INVENTORY", ex, "InventoryTotal"); }
            return total;
        }

        private IEnumerator RunQueue(Agent agent, Sheet sheet, List<ParsedReply> steps, int generation = 0, int relChange = 0, bool debugBang = false)
        {
            QueueOutcome outcome = new QueueOutcome();
            outcome.DebugBang = debugBang;
            yield return StartCoroutine(RunQueueInner(agent, sheet, steps, generation, outcome));
            bool hasAction = false;
            foreach (ParsedReply step in steps) if (step.Verb != "none") hasAction = true;
            int appliedRel = relChange;
            if (appliedRel > 0 && hasAction && !outcome.AnySuccess) appliedRel = 0;
            LogHyper("REL", "postExecution parsedRelChange=" + relChange + " appliedRelChange=" + appliedRel + " anyStepSuccess=" + outcome.AnySuccess + " hasAction=" + hasAction + " sheetRelBefore=" + (sheet != null ? sheet.Rel : 0));
            if (agent != null && sheet != null && appliedRel != 0) ApplyRel(agent, sheet, appliedRel);
            LogHyper("REL", "sheetRelAfter=" + (sheet != null ? sheet.Rel : 0) + " npc=" + AgentState(agent));
        }

        private IEnumerator RunQueueInner(Agent agent, Sheet sheet, List<ParsedReply> steps, int generation, QueueOutcome outcome)
        {
            if (agent != null && DebugRoomFrozen.Remove(agent.agentID))
            {
                agent.tempDontMove = false;
                try { agent.SetDefaultGoal("Idle"); } catch { }
                LogHyper("DEBUGROOM", "unfroze npc for queue npc=" + agent.agentName + "/" + agent.agentID);
            }
            LogHyper("QUEUE", "RunQueue begin steps=" + steps.Count + " sheet{" + SheetState(sheet) + "} npc=" + AgentState(agent));
            for (int sIdx = 0; sIdx < steps.Count; sIdx++) LogHyper("QUEUE", "planned step " + (sIdx + 1) + "/" + steps.Count + " {" + ParsedState(steps[sIdx]) + "}");
            bool suspendFollow = false;
            foreach (ParsedReply planned in steps) if (planned.Verb != "follow" && planned.Verb != "follower" && planned.Verb != "stopfollow") suspendFollow = true;
            bool wasFollowing = suspendFollow && agent.job == "Follow";
            if (wasFollowing)
            {
                agent.job = "";
                agent.jobCode = jobType.None;
                agent.SetFollowing(null);
                LogHyper("QUEUE", "follow suspended during queue npc=" + agent.agentName + "/" + agent.agentID);
            }
            for (int i = 0; i < steps.Count; i++)
            {
                if (generation != 0 && QueueGenerations.ContainsKey(agent.agentID) && QueueGenerations[agent.agentID] != generation)
                {
                    LogHyper("QUEUE", "queue superseded by newer command, aborting gen=" + generation);
                    break;
                }
                ParsedReply step = steps[i];
                if (agent == null || agent.dead)
                {
                    LogTask(step.Verb, false, "queue aborted step " + (i + 1) + "/" + steps.Count + " agent gone or dead");
                    break;
                }
                QueueCheck check = new QueueCheck();
                check.Generation = generation;
                check.DebugBang = outcome.DebugBang;
                check.StartPos = agent.tr.position;
                check.InventoryBefore = InventoryTotal(agent);
                PrepareDiscountCheck(agent, step, check);
                check.HaggleCountBefore = PriceOverrideSetCounts.ContainsKey(agent.agentID) ? PriceOverrideSetCounts[agent.agentID] : 0;
                check.TradeCountBefore = TradeProposalCounts.ContainsKey(agent.agentID) ? TradeProposalCounts[agent.agentID] : 0;
                Agent player = GameController.gameController != null ? GameController.gameController.playerAgent : null;
                check.PlayerDistanceBefore = player != null ? Vector2.Distance(agent.tr.position, player.tr.position) : 0f;
                agent.tempDontMove = false;
                agent.assignedObject = null;
                TerminalUnlockFailures.Remove(agent.agentID);
                Vector3 assignedPosBefore = agent.assignedPos;
                StateSnapshot snapshotBefore = CaptureSnapshot(agent, null);
                LogHyper("QUEUE", "step " + (i + 1) + "/" + steps.Count + " pre-execute {" + ParsedState(step) + "} inventoryBefore=" + check.InventoryBefore + " playerDistBefore=" + F(check.PlayerDistanceBefore) + " assignedPosBefore=" + assignedPosBefore + " npc=" + AgentState(agent));
                VerbExecutor.Execute(agent, sheet, step, check);
                check.AttackVictimHealthBefore = check.AttackVictim != null ? check.AttackVictim.health : 0f;
                if (step.Verb == "break" && check.BreakTarget != null)
                {
                    int breakTargetId = check.BreakTarget.GetInstanceID();
                    int previousOwner;
                    if (BreakTargetOwners.TryGetValue(breakTargetId, out previousOwner) && previousOwner != agent.agentID)
                    {
                        QueueGenerations[previousOwner] = (QueueGenerations.ContainsKey(previousOwner) ? QueueGenerations[previousOwner] : 0) + 1;
                        LogHyper("QUEUE", "break target overlap, cancelled queue of agent " + previousOwner + " target=" + ObjectState(check.BreakTarget));
                    }
                    BreakTargetOwners[breakTargetId] = agent.agentID;
                }
                LogHyper("QUEUE", "step " + (i + 1) + "/" + steps.Count + " post-execute verb=" + step.Verb + " pendingBreak=" + ObjectState(check.BreakTarget) + " pendingGrab=" + ItemState(check.GrabItem) + " npc=" + AgentState(agent));
                check.GoalsAfterExecute = agent.brain != null && agent.brain.Goals != null ? agent.brain.Goals.Count : 0;
                if (step.Verb == "break" && check.BreakTarget != null)
                {
                    check.TargetObject = check.BreakTarget;
                    check.TargetPos = check.TargetObject.tr.position;
                    check.HasTargetPos = true;
                }
                else if (step.Verb == "hack" && check.HackTarget != null)
                {
                    check.TargetObject = check.HackTarget as ObjectReal;
                    check.TargetPos = check.HackTarget.tr.position;
                    check.HasTargetPos = true;
                }
                else if (agent.assignedObject != null && ((step.Verb == "unlock" || step.Verb == "lockpick") || step.Verb == "steal" || step.Verb == "interact"))
                {
                    check.TargetObject = agent.assignedObject;
                    check.TargetPos = agent.assignedObject.tr.position;
                    check.HasTargetPos = true;
                }
                else if ((step.Verb == "gohere" || step.Verb == "ruckus") && check.GoResolved)
                {
                    check.TargetPos = check.GoPos;
                    check.HasTargetPos = true;
                }
                else if (step.Verb == "shakedown" && check.ShakedownVictim != null)
                {
                    check.TargetPos = check.ShakedownVictim.tr.position;
                    check.HasTargetPos = true;
                }
                else if (step.Verb == "grab" || step.Verb == "break" || (step.Verb == "unlock" || step.Verb == "lockpick") || step.Verb == "steal" || step.Verb == "interact")
                {
                    check.TargetPos = agent.assignedPos;
                    check.HasTargetPos = true;
                }
                if (check.TargetObject != null)
                {
                    StateSnapshot targetSnap = CaptureSnapshot(agent, check.TargetObject);
                    snapshotBefore.HasTarget = targetSnap.HasTarget;
                    snapshotBefore.TargetLocked = targetSnap.TargetLocked;
                    snapshotBefore.TargetDestroyed = targetSnap.TargetDestroyed;
                }
                LogTask(step.Verb, true, "start step " + (i + 1) + "/" + steps.Count + " target=" + step.Target + " amount=" + step.Amount + " npc=" + agent.agentName + " pos=" + agent.tr.position);
                LogHyper("QUEUE", "step " + (i + 1) + "/" + steps.Count + " targetResolution hasTargetPos=" + check.HasTargetPos + " targetPos=" + check.TargetPos + " targetObject=" + ObjectState(check.TargetObject) + " goalsAfterExecute=" + check.GoalsAfterExecute);
                bool unresolved = (step.Verb == "shakedown" && check.ShakedownVictim == null) || ((step.Verb == "gohere" || step.Verb == "ruckus") && !check.GoResolved) || (step.Verb == "hack" && check.HackTarget == null) || (step.Verb == "break" && check.BreakTarget == null) || (((step.Verb == "unlock" || step.Verb == "lockpick") || step.Verb == "steal" || step.Verb == "interact") && agent.assignedObject == null) || (step.Verb == "grab" && check.GrabItem == null);
                if (unresolved)
                {
                    check.ArrivalOk = false;
                    check.ArrivalReason = "target unresolved target=" + step.Target;
                    check.ExecutionOk = false;
                    check.ExecutionReason = "not executed, target unresolved";
                    LogTask(step.Verb, false, "arrival step " + (i + 1) + "/" + steps.Count + " " + check.ArrivalReason);
                    LogTask(step.Verb, false, "complete step " + (i + 1) + "/" + steps.Count + " arrival=False execution=False " + check.ExecutionReason);
                    LogStepVerdict(agent, step, i, steps.Count, check, snapshotBefore, outcome);
                    if (step.Verb == "hack") RestoreHackEmployer(agent, check);
                    if (i + 1 < steps.Count && (step.Verb == "unlock" || step.Verb == "lockpick" || step.Verb == "grab" || step.Verb == "follow" || step.Verb == "steal"))
                    {
                        LogTask(step.Verb, false, "step " + (i + 1) + "/" + steps.Count + " unresolved prerequisite, aborting dependent steps");
                        break;
                    }
                    continue;
                }
                yield return WaitArrival(agent, step, check, generation);
                LogTask(step.Verb, check.ArrivalOk, "arrival step " + (i + 1) + "/" + steps.Count + " " + check.ArrivalReason);
                bool supersededNow = generation != 0 && QueueGenerations.ContainsKey(agent.agentID) && QueueGenerations[agent.agentID] != generation;
                bool travelVerb = step.Verb == "break" || step.Verb == "unlock" || step.Verb == "lockpick" || step.Verb == "steal" || step.Verb == "grab" || step.Verb == "interact" || step.Verb == "hack" || step.Verb == "gohere" || step.Verb == "ruckus" || step.Verb == "shakedown";
                if (supersededNow || (travelVerb && (!check.ArrivalOk || check.TerminalFailure)))
                {
                    check.ExecutionOk = false;
                    if (string.IsNullOrEmpty(check.ExecutionReason) || check.ExecutionReason == "not executed, target unresolved") check.ExecutionReason = supersededNow ? "queue superseded during arrival" : "arrival failed, execution skipped: " + check.ArrivalReason;
                    LogHyper("QUEUE", "skipping WaitExecution verb=" + step.Verb + " superseded=" + supersededNow + " arrivalOk=" + check.ArrivalOk + " terminal=" + check.TerminalFailure);
                }
                else yield return WaitExecution(agent, step, check, generation);
                LogTask(step.Verb, check.ArrivalOk && check.ExecutionOk, "complete step " + (i + 1) + "/" + steps.Count + " arrival=" + check.ArrivalOk + " execution=" + check.ExecutionOk + " " + check.ExecutionReason + " job=" + agent.job + " goals=" + (agent.brain != null && agent.brain.Goals != null ? agent.brain.Goals.Count : 0));
                if ((step.Verb == "gohere" || step.Verb == "ruckus") && check.CommanderSet && agent.commander == player && agent.employer != player) { agent.commander = check.PrevCommander; LogHyper("QUEUE", "commander restored after " + step.Verb + " npc=" + agent.agentName + "/" + agent.agentID); }
                bool retryEligible = (!check.ArrivalOk || !check.ExecutionOk) && !check.TerminalFailure && !(check.TargetObject != null && check.TargetObject.destroyed) && (step.Verb == "grab" || (step.Verb == "unlock" || step.Verb == "lockpick") || step.Verb == "steal" || step.Verb == "break");
                string verdict = LogStepVerdict(agent, step, i, steps.Count, check, snapshotBefore, outcome, !retryEligible, 1);
                if (verdict == "SUCCESS" && step.Verb != "none" && step.Verb != "trade") outcome.AnySuccess = true;
                if (step.Verb == "hack") RestoreHackEmployer(agent, check);
                if (retryEligible)
                {
                    LogTask(step.Verb, false, "step " + (i + 1) + "/" + steps.Count + " failed first attempt, retrying once");
                    check = new QueueCheck();
                    check.Generation = generation;
                    check.DebugBang = outcome.DebugBang;
                    check.StartPos = agent.tr.position;
                    check.TradeCountBefore = TradeProposalCounts.ContainsKey(agent.agentID) ? TradeProposalCounts[agent.agentID] : 0;
                    check.InventoryBefore = InventoryTotal(agent);
                    PrepareDiscountCheck(agent, step, check);
                check.HaggleCountBefore = PriceOverrideSetCounts.ContainsKey(agent.agentID) ? PriceOverrideSetCounts[agent.agentID] : 0;
                    check.PlayerDistanceBefore = player != null ? Vector2.Distance(agent.tr.position, player.tr.position) : 0f;
                    agent.tempDontMove = false;
                    agent.assignedObject = null;
                    TerminalUnlockFailures.Remove(agent.agentID);
                    StateSnapshot retryBefore = CaptureSnapshot(agent, null);
                    VerbExecutor.Execute(agent, sheet, step, check);
                    check.AttackVictimHealthBefore = check.AttackVictim != null ? check.AttackVictim.health : 0f;
                    if (step.Verb == "break" && check.BreakTarget != null) { check.TargetObject = check.BreakTarget; check.TargetPos = check.TargetObject.tr.position; check.HasTargetPos = true; }
                    else if (agent.assignedObject != null && ((step.Verb == "unlock" || step.Verb == "lockpick") || step.Verb == "steal" || step.Verb == "interact")) { check.TargetObject = agent.assignedObject; check.TargetPos = agent.assignedObject.tr.position; check.HasTargetPos = true; }
                    else { check.TargetPos = agent.assignedPos; check.HasTargetPos = true; }
                    if (check.TargetObject != null) { StateSnapshot retryTargetSnap = CaptureSnapshot(agent, check.TargetObject); retryBefore.HasTarget = retryTargetSnap.HasTarget; retryBefore.TargetLocked = retryTargetSnap.TargetLocked; retryBefore.TargetDestroyed = retryTargetSnap.TargetDestroyed; }
                    bool retryUnresolved = (step.Verb == "break" && check.BreakTarget == null) || (((step.Verb == "unlock" || step.Verb == "lockpick") || step.Verb == "steal" || step.Verb == "interact") && agent.assignedObject == null) || (step.Verb == "grab" && check.GrabItem == null);
                    if (!retryUnresolved)
                    {
                        yield return WaitArrival(agent, step, check, generation);
                        bool retrySuperseded = generation != 0 && QueueGenerations.ContainsKey(agent.agentID) && QueueGenerations[agent.agentID] != generation;
                        if (retrySuperseded || !check.ArrivalOk || check.TerminalFailure)
                        {
                            check.ExecutionOk = false;
                            check.ExecutionReason = retrySuperseded ? "queue superseded during retry arrival" : "retry arrival failed, execution skipped: " + check.ArrivalReason;
                        }
                        else yield return WaitExecution(agent, step, check, generation);
                        if (step.Verb == "hack") RestoreHackEmployer(agent, check);
                        string retryVerdict = LogStepVerdict(agent, step, i, steps.Count, check, retryBefore, outcome, true, 2);
                        if (retryVerdict == "SUCCESS" && step.Verb != "none") outcome.AnySuccess = true;
                        LogTask(step.Verb, check.ArrivalOk && check.ExecutionOk, "retry step " + (i + 1) + "/" + steps.Count + " arrival=" + check.ArrivalOk + " execution=" + check.ExecutionOk + " " + check.ExecutionReason);
                    }
                    else
                    {
                        check.ArrivalOk = false;
                        check.ExecutionOk = false;
                        check.ExecutionReason = "retry target unresolved";
                        LogStepVerdict(agent, step, i, steps.Count, check, retryBefore, outcome, true, 2);
                    }
                }
                if (!check.ArrivalOk || !check.ExecutionOk)
                {
                    if (i + 1 < steps.Count && (step.Verb == "unlock" || step.Verb == "lockpick" || step.Verb == "grab" || step.Verb == "follow" || step.Verb == "steal" || step.Verb == "break"))
                    {
                        LogTask(step.Verb, false, "step " + (i + 1) + "/" + steps.Count + " failed prerequisite, aborting dependent steps");
                        break;
                    }
                    continue;
                }
                LogHyper("QUEUE", "step " + (i + 1) + "/" + steps.Count + " succeeded, continuing npc=" + AgentState(agent));
            }
            if (wasFollowing && agent != null && !agent.dead && agent.job != "Follow" && (generation == 0 || !QueueGenerations.ContainsKey(agent.agentID) || QueueGenerations[agent.agentID] == generation))
            {
                Agent restorePlayer = GameController.gameController != null ? GameController.gameController.playerAgent : null;
                if (restorePlayer != null && agent.relationships.GetRel(restorePlayer) == "Aligned")
                {
                    agent.job = "Follow";
                    agent.jobCode = jobType.Follow;
                    agent.SetFollowing(restorePlayer);
                    LogHyper("QUEUE", "follow restored after queue npc=" + agent.agentName + "/" + agent.agentID);
                }
            }
            LogHyper("QUEUE-SUMMARY", "steps=" + steps.Count + " attempted=" + outcome.StepsAttempted + " succeeded=" + outcome.StepsSucceeded + " failed=" + outcome.StepsFailed + " unverified=" + outcome.StepsUnverified + " npc=" + AgentState(agent));
            LogHyper("QUEUE", "RunQueue complete all steps=" + steps.Count + " npc=" + AgentState(agent));
        }

        private static void RestoreHackEmployer(Agent agent, QueueCheck check)
        {
            try
            {
                if (agent == null) return;
                if (check == null || check.HackTarget == null) return;
                HackRestoreState state;
                if (ActiveHacks.TryGetValue(agent.agentID, out state) && state.Agent == agent)
                {
                    if (state.Generation != check.Generation) { LogHyper("HACK", "skipping restore, active hack belongs to newer queue gen=" + state.Generation + " stepGen=" + check.Generation + " npc=" + agent.agentName + "/" + agent.agentID); return; }
                    RestoreActiveHack(state, "queue step end");
                    return;
                }
                RestoreActiveHack(new HackRestoreState { Agent = agent, PrevEmployer = check.HackPrevEmployer, PrevCommander = check.HackPrevCommander, Target = check.HackTarget, StartedAt = Time.time, Generation = check.Generation }, "queue step end unregistered");
            }
            catch (Exception ex) { LogError("HACK", ex, "RestoreHackEmployer"); }
        }

        private IEnumerator WaitArrival(Agent agent, ParsedReply step, QueueCheck check, int generation = 0)
        {
            float timeout = 3f;
            if (step.Verb == "break" || (step.Verb == "unlock" || step.Verb == "lockpick") || step.Verb == "steal" || step.Verb == "grab" || step.Verb == "interact" || step.Verb == "hack" || step.Verb == "gohere" || step.Verb == "ruckus" || step.Verb == "shakedown") timeout = 25f;
            else if (step.Verb == "attack" || step.Verb == "hostile") timeout = 10f;
            else if (step.Verb == "follow" || step.Verb == "follower" || step.Verb == "flee") timeout = 5f;
            LogHyper("ARRIVAL", "begin verb=" + step.Verb + " target=" + Esc(step.Target) + " timeoutSec=" + timeout + " hasTargetPos=" + check.HasTargetPos + " targetPos=" + check.TargetPos + " targetObject=" + ObjectState(check.TargetObject) + " npc=" + AgentState(agent));
            float waited = 0f;
            while (true)
            {
                if (agent == null || agent.dead)
                {
                    check.ArrivalOk = false;
                    check.ArrivalReason = "agent gone or dead";
                    check.TerminalFailure = true;
                    yield break;
                }
                if (generation != 0 && QueueGenerations.ContainsKey(agent.agentID) && QueueGenerations[agent.agentID] != generation)
                {
                    check.ArrivalOk = false;
                    check.ArrivalReason = "queue superseded during arrival gen=" + generation;
                    check.TerminalFailure = true;
                    LogHyper("ARRIVAL", "superseded abort verb=" + step.Verb + " gen=" + generation);
                    yield break;
                }
                Agent player = GameController.gameController != null ? GameController.gameController.playerAgent : null;
                bool arrived = false;
                string reason = "waiting";
                if (step.Verb == "break" || (step.Verb == "unlock" || step.Verb == "lockpick") || step.Verb == "steal" || step.Verb == "grab" || step.Verb == "interact" || step.Verb == "hack")
                {
                    if (step.Verb == "hack" && check.HackTarget != null && check.HackTarget.hiredHackerHacking)
                    {
                        arrived = true;
                        reason = "hiredHackerHacking=true";
                    }
                    else if (step.Verb == "break" && check.TargetObject != null && check.TargetObject.destroyed)
                    {
                        arrived = true;
                        reason = "target destroyed";
                    }
                    else if (check.TargetObject == null && (step.Verb == "break" || (step.Verb == "unlock" || step.Verb == "lockpick") || step.Verb == "steal" || step.Verb == "interact") && check.HasTargetPos && Vector2.Distance(agent.tr.position, check.TargetPos) > 1.4f)
                    {
                        reason = "target object missing";
                    }
                    else if (check.HasTargetPos)
                    {
                        float dist = Vector2.Distance(agent.tr.position, check.TargetPos);
                        arrived = dist <= 1.4f;
                        reason = "dist=" + dist.ToString("0.0");
                    }
                    else
                    {
                        reason = "no target position resolved";
                    }
                }
                else if (step.Verb == "attack" || step.Verb == "hostile")
                {
                    Agent victim = check.AttackVictim != null ? check.AttackVictim : player;
                    if (agent.opponent != null && victim != null && agent.opponent != victim)
                    {
                        LogHyper("ARRIVAL", "attack opponent mismatch opponent=" + agent.opponent.agentName + "/" + agent.opponent.agentID + " victim=" + victim.agentName + "/" + victim.agentID + " clearing and re-asserting");
                        agent.opponent = null;
                        agent.opponentID = -1;
                        if (waited - check.LastReassertAt >= 1f)
                        {
                            check.LastReassertAt = waited;
                            agent.agentActive = true;
                            agent.agentInteractions.Attack(agent, player, victim, true);
                        }
                        reason = "opponent mismatch cleared, victim=" + victim.agentName;
                    }
                    else if (agent.opponent != null && victim != null && agent.opponent == victim)
                    {
                        float dist = Vector2.Distance(agent.tr.position, victim.tr.position);
                        arrived = dist <= 1.6f || victim.dead;
                        reason = "opponent=victim dist=" + dist.ToString("0.0");
                    }
                    else
                    {
                        if (victim != null && waited - check.LastReassertAt >= 2f)
                        {
                            check.LastReassertAt = waited;
                            agent.agentActive = true;
                            agent.agentInteractions.Attack(agent, player, victim, true);
                            LogHyper("ARRIVAL", "attack re-asserted victim=" + victim.agentName + "/" + victim.agentID + " job=" + agent.job);
                        }
                        reason = "no opponent, victim=" + (victim != null ? victim.agentName : "none");
                    }
                }
                else if (step.Verb == "follow" || step.Verb == "follower")
                {
                    arrived = agent.job == "Follow";
                    reason = "job=" + agent.job;
                }
                else if (step.Verb == "flee")
                {
                    arrived = HasGoal<GoalFlee>(agent);
                    reason = "flee goal=" + arrived;
                }
                else if (step.Verb == "gohere" || step.Verb == "ruckus")
                {
                    if (check.HasTargetPos)
                    {
                        float dist = Vector2.Distance(agent.tr.position, check.TargetPos);
                        arrived = dist <= 1.6f;
                        reason = "job=" + agent.job + " target dist=" + dist.ToString("0.0");
                    }
                    else reason = "no target position resolved";
                }
                else if (step.Verb == "shakedown")
                {
                    if (check.ShakedownVictim == null) reason = "no victim";
                    else if (check.ShakedownVictim.dead) { arrived = false; reason = "victim dead"; check.TerminalFailure = true; }
                    else
                    {
                        float dist = Vector2.Distance(agent.tr.position, check.ShakedownVictim.tr.position);
                        arrived = dist <= 2.2f;
                        reason = "victim=" + check.ShakedownVictim.agentName + " dist=" + dist.ToString("0.0");
                        if (!arrived && player != null && Vector2.Distance(agent.assignedPos, check.ShakedownVictim.tr.position) > 2f && waited - check.LastReassertAt >= 2f)
                        {
                            check.LastReassertAt = waited;
                            agent.agentActive = true;
                            agent.tempDontMove = false;
                            agent.agentInteractions.GoHere(agent, player, check.ShakedownVictim.tr.position);
                            LogHyper("ARRIVAL", "shakedown GoHere re-issued, victim moved dist=" + dist.ToString("0.0"));
                        }
                    }
                }
                else if (step.Verb == "give" || step.Verb == "discount" || step.Verb == "haggle" || step.Verb == "receive" || step.Verb == "invite" || step.Verb == "befriend" || step.Verb == "hire")
                {
                    float dist = player != null ? Vector2.Distance(agent.tr.position, player.tr.position) : 999f;
                    arrived = dist <= 3.5f;
                    reason = "player dist=" + dist.ToString("0.0");
                }
                else
                {
                    arrived = true;
                    reason = "no travel needed";
                }
                if (step.Verb == "grab" && !arrived && check.GrabItem != null && agent.defaultGoal != "GoGet")
                {
                    agent.SetGoGettingTarget(check.GrabItem);
                    agent.SetDefaultGoal("GoGet");
                    agent.agentActive = true;
                    LogHyper("ARRIVAL", "grab goal re-asserted target=" + ItemState(check.GrabItem));
                }
                if (step.Verb == "break" && !arrived && check.TargetObject != null && !check.TargetObject.destroyed && player != null && waited - check.LastReassertAt >= 2f && agent.job != "Attack")
                {
                    check.LastReassertAt = waited;
                    if (check.TargetObject.objectAgent == null) check.TargetObject.SpawnObjectAgent();
                    agent.agentActive = true;
                    agent.tempDontMove = false;
                    agent.assignedPos = check.TargetObject.tr.position;
                    agent.agentInteractions.Attack(agent, player, check.TargetObject, true);
                    LogHyper("ARRIVAL", "break goal re-asserted target=" + ObjectState(check.TargetObject) + " job=" + agent.job);
                }
                if (step.Verb == "hack" && !arrived && check.HackTarget != null && player != null && agent.job != "HackSomething" && waited - check.LastReassertAt >= 4f)
                {
                    check.LastReassertAt = waited;
                    agent.agentActive = true;
                    agent.tempDontMove = false;
                    RegisterActiveHack(agent, check.HackPrevEmployer, check.HackPrevCommander, check.HackTarget, check.Generation);
                    agent.employer = player;
                    agent.commander = player;
                    agent.agentInteractions.HackSomething(agent, player, check.HackTarget);
                    LogHyper("ARRIVAL", "hack job re-asserted target=" + check.HackTarget.objectName + " job=" + agent.job);
                }
                if ((step.Verb == "unlock" || step.Verb == "lockpick") && TerminalUnlockFailures.ContainsKey(agent.agentID))
                {
                    check.TerminalFailure = true;
                    check.ArrivalOk = false;
                    check.ArrivalReason = "terminal unlock failure: " + TerminalUnlockFailures[agent.agentID];
                    LogHyper("ARRIVAL", "TERMINAL unlock fail-fast reason=" + Esc(check.ArrivalReason));
                    yield break;
                }
                if (VerboseEnabled()) LogHyper("ARRIVAL-POLL", "verb=" + step.Verb + " waited=" + F(waited) + "/" + timeout + " arrived=" + arrived + " reason=" + Esc(reason) + " pos=" + agent.tr.position + " job=" + Esc(agent.job) + " defaultGoal=" + Esc(agent.defaultGoal) + " assignedPos=" + agent.assignedPos + " assignedObject=" + ObjectState(agent.assignedObject) + " opponent=" + (agent.opponent != null ? agent.opponent.agentName + "/" + agent.opponent.agentID : "none") + " goals{" + GoalsState(agent) + "}");
                if (arrived)
                {
                    check.ArrivalOk = true;
                    check.ArrivalReason = reason;
                    LogHyper("ARRIVAL", "ok verb=" + step.Verb + " waited=" + F(waited) + " reason=" + Esc(reason) + " npc=" + AgentState(agent));
                    yield break;
                }
                if (waited >= timeout)
                {
                    check.ArrivalOk = false;
                    check.ArrivalReason = "timeout " + timeout + "s " + reason;
                    LogHyper("ARRIVAL", "TIMEOUT verb=" + step.Verb + " waited=" + F(waited) + " reason=" + Esc(check.ArrivalReason) + " npc=" + AgentState(agent));
                    LogNearbySnapshot("ARRIVAL-TIMEOUT-NEARBY", agent);
                    yield break;
                }
                waited += 0.25f;
                yield return new WaitForSeconds(0.25f);
            }
        }

        private static bool HasGoal<T>(Agent agent) where T : Goal
        {
            try
            {
                foreach (Goal goal in agent.brain.Goals)
                {
                    if (goal is T) return true;
                }
            }
            catch (Exception ex) { LogError("GOALS", ex, "HasGoal " + typeof(T).Name); }
            return false;
        }

        private IEnumerator WaitExecution(Agent agent, ParsedReply step, QueueCheck check, int generation = 0)
        {
            float timeout = 3f;
            if ((step.Verb == "unlock" || step.Verb == "lockpick") || step.Verb == "steal" || step.Verb == "grab") timeout = 6f;
            else if (step.Verb == "break") timeout = 20f;
            else if (step.Verb == "attack" || step.Verb == "hostile") timeout = 10f;
            else if (step.Verb == "hack") timeout = 15f;
            LogHyper("EXECUTION", "begin verb=" + step.Verb + " target=" + Esc(step.Target) + " amount=" + step.Amount + " timeoutSec=" + timeout + " inventoryBefore=" + check.InventoryBefore + " arrivalOk=" + check.ArrivalOk + " targetObject=" + ObjectState(check.TargetObject) + " npc=" + AgentState(agent));
            float waited = 0f;
            while (true)
            {
                if (agent == null || agent.dead)
                {
                    check.ExecutionOk = false;
                    check.ExecutionReason = "agent gone or dead";
                    check.TerminalFailure = true;
                    yield break;
                }
                if (generation != 0 && QueueGenerations.ContainsKey(agent.agentID) && QueueGenerations[agent.agentID] != generation)
                {
                    check.ExecutionOk = false;
                    check.ExecutionReason = "queue superseded during execution gen=" + generation;
                    check.TerminalFailure = true;
                    LogHyper("EXECUTION", "superseded abort verb=" + step.Verb + " gen=" + generation);
                    yield break;
                }
                Agent player = GameController.gameController != null ? GameController.gameController.playerAgent : null;
                bool done = false;
                string reason = "waiting";
                switch (step.Verb)
                {
                    case "break":
                        done = check.TargetObject == null || check.TargetObject.destroyed || !check.TargetObject.gameObject.activeInHierarchy;
                        reason = "object=" + (check.TargetObject != null ? check.TargetObject.objectName + " destroyed=" + check.TargetObject.destroyed : "gone") + " job=" + agent.job + " reattacks=" + check.BreakReattacks;
                        if (!done && check.TargetObject != null && player != null && waited >= 2f && check.BreakReattacks < 6 && agent.job != "Attack" && waited - check.LastReassertAt >= 2f)
                        {
                            check.BreakReattacks++;
                            check.LastReassertAt = waited;
                            if (check.TargetObject.objectAgent == null) check.TargetObject.SpawnObjectAgent();
                            agent.agentActive = true;
                            agent.agentInteractions.Attack(agent, player, check.TargetObject, true);
                            LogHyper("EXECUTION", "break re-attack " + check.BreakReattacks + " target=" + ObjectState(check.TargetObject) + " job=" + agent.job);
                        }
                        break;
                    case "grab":
                        done = InventoryTotal(agent) > check.InventoryBefore;
                        reason = "inventory " + check.InventoryBefore + "->" + InventoryTotal(agent);
                        break;
                    case "unlock":
                    case "lockpick":
                        if (TerminalUnlockFailures.ContainsKey(agent.agentID))
                        {
                            done = false;
                            check.TerminalFailure = true;
                            reason = "terminal unlock failure: " + TerminalUnlockFailures[agent.agentID];
                            break;
                        }
                        Door door = check.TargetObject as Door;
                        Safe safe = check.TargetObject as Safe;
                        done = (door != null && !door.locked) || (safe != null && !safe.locked);
                        reason = door != null ? "door locked=" + door.locked : (safe != null ? "safe locked=" + safe.locked : "no door/safe target");
                        break;
                    case "steal":
                        if (TerminalUnlockFailures.ContainsKey(agent.agentID))
                        {
                            done = false;
                            check.TerminalFailure = true;
                            reason = "terminal failure: " + TerminalUnlockFailures[agent.agentID];
                            break;
                        }
                        bool containerEmpty = false;
                        if (check.TargetObject != null && check.TargetObject.objectInvDatabase != null)
                        {
                            containerEmpty = true;
                            foreach (InvItem lootCheck in check.TargetObject.objectInvDatabase.InvItemList) if (lootCheck.invItemCount > 0) containerEmpty = false;
                        }
                        done = InventoryTotal(agent) > check.InventoryBefore;
                        if (!done && containerEmpty && waited >= 0.5f) check.TerminalFailure = true;
                        reason = "inventory " + check.InventoryBefore + "->" + InventoryTotal(agent) + " containerEmpty=" + containerEmpty + " terminal=" + check.TerminalFailure;
                        break;
                    case "give":
                    case "drop":
                        done = InventoryTotal(agent) < check.InventoryBefore;
                        reason = "inventory " + check.InventoryBefore + "->" + InventoryTotal(agent);
                        break;
                    case "discount":
                        int expectedPercent = !step.AmountSet ? 25 : Mathf.Clamp(step.Amount, 1, 90);
                        if (check.DiscountScopeKeys == null || check.DiscountScopeKeys.Count == 0)
                        {
                            done = false;
                            check.TerminalFailure = true;
                            reason = "targeted discount rejected target=" + Esc(step.Target) + " " + check.DiscountFailReason;
                            break;
                        }
                        bool discountStored = true;
                        int discountMinCount = int.MaxValue;
                        List<string> discountScopeState = new List<string>();
                        foreach (string scopeKey in check.DiscountScopeKeys)
                        {
                            int storedPercent;
                            bool hasPercent = Discounts.TryGetValue(scopeKey, out storedPercent);
                            if (!hasPercent || storedPercent != expectedPercent) discountStored = false;
                            int scopeCount = DiscountSetCounts.ContainsKey(scopeKey) ? DiscountSetCounts[scopeKey] : 0;
                            if (scopeCount < discountMinCount) discountMinCount = scopeCount;
                            discountScopeState.Add(scopeKey + "=" + (hasPercent ? storedPercent.ToString() : "none") + "x" + scopeCount);
                        }
                        done = discountStored && discountMinCount > check.DiscountCountBefore;
                        reason = "targeted discount target=" + Esc(step.Target) + " expectedPercent=" + expectedPercent + " scopes=[" + string.Join(",", discountScopeState.ToArray()) + "] setCount " + check.DiscountCountBefore + "->" + discountMinCount;
                        break;
                    case "haggle":
                        int hagglePrice = Mathf.Clamp(step.Amount, 1, 9999);
                        List<string> haggleTx = HaggleTransactions(agent.agentName, step.Target);
                        int haggleCountNow = PriceOverrideSetCounts.ContainsKey(agent.agentID) ? PriceOverrideSetCounts[agent.agentID] : 0;
                        bool haggleStored = haggleTx.Count > 0;
                        foreach (string txName in haggleTx)
                        {
                            int storedPrice;
                            if (!PriceOverrides.TryGetValue(agent.agentID + "|" + txName, out storedPrice) || storedPrice != hagglePrice) haggleStored = false;
                        }
                        done = haggleStored && haggleCountNow > check.HaggleCountBefore;
                        reason = "hagglePrice=" + hagglePrice + " transactions=[" + string.Join(",", haggleTx.ToArray()) + "] stored=" + haggleStored + " setCount " + check.HaggleCountBefore + "->" + haggleCountNow;
                        break;
                    case "hack":
                        done = check.HackTarget != null && check.HackTarget.hiredHackerHacking;
                        reason = "hiredHackerHacking=" + (check.HackTarget != null && check.HackTarget.hiredHackerHacking) + " job=" + agent.job + " isOperating=" + agent.isOperating + " employerIsPlayer=" + (player != null && agent.employer == player);
                        if (!done && check.HackTarget != null && player != null && agent.job != "HackSomething" && waited - check.LastReassertAt >= 4f)
                        {
                            check.LastReassertAt = waited;
                            agent.agentActive = true;
                            agent.tempDontMove = false;
                            RegisterActiveHack(agent, check.HackPrevEmployer, check.HackPrevCommander, check.HackTarget, check.Generation);
                            agent.employer = player;
                            agent.commander = player;
                            agent.agentInteractions.HackSomething(agent, player, check.HackTarget);
                            LogHyper("EXECUTION", "hack job re-asserted target=" + check.HackTarget.objectName);
                        }
                        break;
                    case "hire":
                        done = player != null && ((agent.employer == player && !ActiveHacks.ContainsKey(agent.agentID)) || agent.job == "Follow");
                        reason = "employerIsPlayer=" + (player != null && agent.employer == player) + " job=" + agent.job + " rel=" + (player != null ? agent.relationships.GetRel(player) : "none");
                        break;
                    case "gohere":
                        done = check.ArrivalOk && (agent.job == "GoHere" || agent.job == "Follow" || Vector2.Distance(agent.tr.position, check.StartPos) > 0.5f || Vector2.Distance(check.StartPos, check.TargetPos) <= 1.6f);
                        reason = "arrival=" + check.ArrivalOk + " job=" + agent.job + " moved=" + Vector2.Distance(agent.tr.position, check.StartPos).ToString("0.0") + " assignedPos=" + agent.assignedPos;
                        break;
                    case "ruckus":
                        done = check.ArrivalOk && (agent.job == "Ruckus" || agent.job == "CauseRuckus");
                        reason = "arrival=" + check.ArrivalOk + " job=" + agent.job + " assignedPos=" + agent.assignedPos;
                        break;
                    case "shakedown":
                        if (check.ShakedownVictim == null)
                        {
                            done = false;
                            check.TerminalFailure = true;
                            reason = "shakedown victim unresolved";
                            break;
                        }
                        if (check.ArrivalOk && !check.ShakedownCalled && !check.ShakedownVictim.dead)
                        {
                            check.ShakedownCalled = true;
                            check.ShakedownVictim.agentInteractions.Shakedown(check.ShakedownVictim, agent);
                            LogHyper("EXECUTION", "shakedown called victim=" + check.ShakedownVictim.agentName + "/" + check.ShakedownVictim.agentID + " shaker=" + agent.agentName + "/" + agent.agentID);
                        }
                        done = check.ShakedownVictim.oma.shookDown && check.ShakedownVictim.shookDownAgent == agent;
                        string victimRel = check.ShakedownVictim.relationships.GetRel(agent);
                        if (!done && check.ShakedownCalled && waited >= 0.5f && victimRel == "Hateful" && check.ShakedownVictim.opponent == agent) check.TerminalFailure = true;
                        reason = "victim=" + check.ShakedownVictim.agentName + " shookDown=" + check.ShakedownVictim.oma.shookDown + " shookDownAgentIsNpc=" + (check.ShakedownVictim.shookDownAgent == agent) + " victimRelToNpc=" + victimRel + " victimOpponentIsNpc=" + (check.ShakedownVictim.opponent == agent) + " called=" + check.ShakedownCalled;
                        break;
                    case "buyround":
                        done = BuyRoundDone && BuyRoundAgentId == agent.agentID;
                        reason = "buyRoundDone=" + BuyRoundDone;
                        break;
                    case "befriend":
                        string befriendCheckRel = player != null ? agent.relationships.GetRel(player) : "";
                        done = befriendCheckRel == "Friendly" || befriendCheckRel == "Loyal" || befriendCheckRel == "Aligned";
                        reason = "rel=" + befriendCheckRel;
                        break;
                    case "interact":
                        string interactStateNow = VerbExecutor.InteractStateOf(check.TargetObject);
                        if (check.InteractStateBefore != "" && check.InteractStateBefore != "unobservable" && interactStateNow != "unobservable")
                        {
                            done = check.ArrivalOk && interactStateNow != check.InteractStateBefore;
                            reason = "state " + check.InteractStateBefore + "->" + interactStateNow + " arrival=" + check.ArrivalOk;
                        }
                        else
                        {
                            done = check.ArrivalOk && waited >= 0.5f;
                            reason = "interacted arrival=" + check.ArrivalOk + " stateUnverified before=" + check.InteractStateBefore + " now=" + interactStateNow;
                        }
                        break;
                    case "threaten":
                        string threatenRel = player != null ? agent.relationships.GetRel(player) : "";
                        bool fleeing = agent.brain.Goals.Exists(g => g.goalCode == goalType.Flee);
                        done = agent.wantsToExit || fleeing;
                        if (!done && threatenRel == "Hateful" && waited >= 0.5f) check.TerminalFailure = true;
                        reason = "rel=" + threatenRel + " wantsToExit=" + agent.wantsToExit + " fleeGoal=" + fleeing + " terminalAngryStayed=" + check.TerminalFailure;
                        break;
                    case "leavetown":
                        done = agent.wantsToExit;
                        reason = "wantsToExit=" + agent.wantsToExit;
                        break;
                    case "release":
                        if (check.ReleaseTarget == null)
                        {
                            done = false;
                            check.TerminalFailure = true;
                            reason = "release target unresolved";
                        }
                        else
                        {
                            done = check.ReleaseTarget.slaveOwners.Count == 0 && !check.ReleaseTarget.enslavedByPlayer && !check.ReleaseTarget.enslavedByPlayerLight;
                            reason = "slaveOwners=" + check.ReleaseTarget.slaveOwners.Count + " enslavedByPlayer=" + check.ReleaseTarget.enslavedByPlayer + " enslavedByPlayerLight=" + check.ReleaseTarget.enslavedByPlayerLight;
                        }
                        break;
                    case "trade":
                        int tradeCountNow = TradeProposalCounts.ContainsKey(agent.agentID) ? TradeProposalCounts[agent.agentID] : 0;
                        bool tradeRecorded = tradeCountNow > check.TradeCountBefore;
                        bool tradeOk = tradeRecorded && TradeProposalOk.ContainsKey(agent.agentID) && TradeProposalOk[agent.agentID];
                        done = tradeOk;
                        if (tradeRecorded && !tradeOk) check.TerminalFailure = true;
                        reason = tradeRecorded ? (tradeOk ? "pending trade created, awaiting player confirmation, nothing moved yet: " : "trade proposal failed: ") + (TradeProposalResults.ContainsKey(agent.agentID) ? TradeProposalResults[agent.agentID] : "") : "trade proposal not recorded yet";
                        break;
                    case "receive":
                        done = ReceiveEnabled && ReceiveAgentId == agent.agentID;
                        reason = "receiveEnabled=" + ReceiveEnabled + " receiveAgent=" + ReceiveAgentId;
                        break;
                    case "follow":
                    case "follower":
                        done = agent.job == "Follow";
                        reason = "job=" + agent.job;
                        break;
                    case "stopfollow":
                        done = agent.job != "Follow";
                        reason = "job=" + agent.job;
                        break;
                    case "wait":
                        agent.tempDontMove = true;
                        done = agent.tempDontMove;
                        reason = "tempDontMove=" + agent.tempDontMove;
                        break;
                    case "flee":
                        float dist = player != null ? Vector2.Distance(agent.tr.position, player.tr.position) : 0f;
                        done = HasGoal<GoalFlee>(agent) || dist > check.PlayerDistanceBefore + 2f;
                        reason = "player dist=" + dist.ToString("0.0");
                        break;
                    case "attack":
                    case "hostile":
                        Agent victim = check.AttackVictim != null ? check.AttackVictim : player;
                        bool opponentIsVictim = victim != null && agent.opponent == victim;
                        bool victimHurt = victim != null && (victim.dead || victim.health < check.AttackVictimHealthBefore - 0.5f);
                        float victimDist = victim != null ? Vector2.Distance(agent.tr.position, victim.tr.position) : 999f;
                        if (agent.opponent != null && victim != null && agent.opponent != victim)
                        {
                            LogHyper("EXECUTION", "attack opponent mismatch opponent=" + agent.opponent.agentName + "/" + agent.opponent.agentID + " victim=" + victim.agentName + "/" + victim.agentID + " clearing");
                            agent.opponent = null;
                            agent.opponentID = -1;
                            opponentIsVictim = false;
                        }
                        if (!victimHurt && victim != null && !victim.dead && waited - check.LastReassertAt >= 2f && !opponentIsVictim)
                        {
                            check.LastReassertAt = waited;
                            agent.agentActive = true;
                            agent.agentInteractions.Attack(agent, player, victim, true);
                            LogHyper("EXECUTION", "attack re-asserted victim=" + victim.agentName + "/" + victim.agentID);
                        }
                        done = victimHurt || (opponentIsVictim && victimDist <= 1.6f && waited >= 3f);
                        reason = "opponent=" + (agent.opponent != null ? agent.opponent.agentName + "/" + agent.opponent.agentID : "none") + " victim=" + (victim != null ? victim.agentName + "/" + victim.agentID : "none") + " opponentIsVictim=" + opponentIsVictim + " victimHealth " + F(check.AttackVictimHealthBefore) + "->" + (victim != null ? F(victim.health) : "n/a") + " victimDead=" + (victim != null && victim.dead) + " dist=" + victimDist.ToString("0.0");
                        break;
                    case "invite":
                        string rel = player != null ? agent.relationships.GetRel(player) : "";
                        done = rel == "Friendly" || rel == "Loyal" || rel == "Aligned";
                        reason = "rel=" + rel;
                        break;
                    case "suicide":
                        done = agent.dead || agent.health <= 0f;
                        reason = "health=" + agent.health;
                        break;
                    default:
                        done = true;
                        reason = "state checked";
                        break;
                }
                if (step.Verb == "grab" && !done && check.GrabItem != null && agent.defaultGoal != "GoGet")
                {
                    agent.SetGoGettingTarget(check.GrabItem);
                    agent.SetDefaultGoal("GoGet");
                    agent.agentActive = true;
                    LogHyper("EXECUTION", "grab goal re-asserted target=" + ItemState(check.GrabItem));
                }
                if (VerboseEnabled()) LogHyper("EXECUTION-POLL", "verb=" + step.Verb + " waited=" + F(waited) + "/" + timeout + " done=" + done + " reason=" + Esc(reason) + " pos=" + agent.tr.position + " job=" + Esc(agent.job) + " defaultGoal=" + Esc(agent.defaultGoal) + " health=" + F(agent.health) + " dead=" + agent.dead + " inventory{" + InventoryState(agent) + "} goals{" + GoalsState(agent) + "}");
                if (done)
                {
                    check.ExecutionOk = true;
                    check.ExecutionReason = reason;
                    LogHyper("EXECUTION", "ok verb=" + step.Verb + " waited=" + F(waited) + " reason=" + Esc(reason) + " npc=" + AgentState(agent));
                    yield break;
                }
                if (check.TerminalFailure)
                {
                    check.ExecutionOk = false;
                    check.ExecutionReason = "terminal failure, no retry: " + reason;
                    LogHyper("EXECUTION", "TERMINAL verb=" + step.Verb + " waited=" + F(waited) + " reason=" + Esc(check.ExecutionReason) + " npc=" + AgentState(agent));
                    yield break;
                }
                if (waited >= timeout)
                {
                    check.ExecutionOk = false;
                    check.ExecutionReason = "timeout " + timeout + "s " + reason;
                    LogHyper("EXECUTION", "TIMEOUT verb=" + step.Verb + " waited=" + F(waited) + " reason=" + Esc(check.ExecutionReason) + " npc=" + AgentState(agent));
                    LogNearbySnapshot("EXECUTION-TIMEOUT-NEARBY", agent);
                    yield break;
                }
                waited += 0.25f;
                yield return new WaitForSeconds(0.25f);
            }
        }

        private IEnumerator HeadBob()
        {
            Agent player = GameController.gameController != null ? GameController.gameController.playerAgent : null;
            if (player == null) yield break;
            Vector3 start = player.tr.position;
            float t = 0f;
            while (t < 0.6f)
            {
                if (ChatAgent == null) yield break;
                t += Time.deltaTime;
                float offset = Mathf.Abs(Mathf.Sin(t * 18f)) * 0.06f;
                player.tr.position = start + Vector3.up * offset;
                yield return null;
            }
            player.tr.position = start;
        }

        public void ShowNpcLine(Agent npc, string line)
        {
            npc.Say(line);
        }

        private void HandleParseFail()
        {
            LogHyper("PARSE-FAIL", "HandleParseFail sheetNull=" + (ChatSheet == null) + " sheet{" + SheetState(ChatSheet) + "} lastRawChars=" + (LastRaw != null ? LastRaw.Length : 0));
            if (LastRaw != null) LogHyperBlock("PARSE-FAIL-RAW", "raw at drool", LastRaw);
            if (ChatSheet == null)
            {
                return;
            }
            ChatSheet.FailCount++;
            if (ChatSheet.FailCount >= 3)
            {
                if (ChatAgent != null)
                {
                    ShowNpcLine(ChatAgent, "They look at you, mouth agape. Drool falls.");
                }
                StatusLine = "They look at you, mouth agape. Drool falls.";
                string drool = StatusLine;
                CloseChat("parse fail drool");
                Instance.LogInfo(drool);
            }

        }

        public static void TrimHistory(Sheet sheet)
        {
            int before = sheet.History.Count;
            while (sheet.History.Count > 30)
            {
                sheet.History.RemoveAt(0);
            }
            if (before != sheet.History.Count) LogHyper("HISTORY", "trimmed " + before + "->" + sheet.History.Count + " sheet=" + sheet.ClassName + "/" + sheet.Name);
        }

        public static string RelTag(int rel)
        {
            if (rel <= -8) return "hostile";
            if (rel <= -3) return "annoyed";
            if (rel <= 2) return "neutral";
            if (rel <= 7) return "friendly";
            if (rel <= 13) return "loyal";
            if (rel <= 17) return "aligned";
            return "devoted";
        }

        public static string MoralsTag(int morals)
        {
            if (morals <= -7) return "evil";
            if (morals <= -3) return "bad";
            if (morals <= 2) return "neutral";
            if (morals <= 6) return "good";
            return "saint";
        }

        public static void ApplyRel(Agent npc, Sheet sheet, int change)
        {
            int relBefore = sheet.Rel;
            sheet.Rel = Mathf.Clamp(sheet.Rel + change, -20, 20);
            LogHyper("REL", "ApplyRel change=" + change + " rel " + relBefore + "->" + sheet.Rel + " tag=" + RelTag(sheet.Rel) + " npc=" + (npc != null ? npc.agentName + "/" + npc.agentID : "null"));
            Agent player = GameController.gameController.playerAgent;
            if (player == null)
            {
                return;
            }
            string tag = RelTag(sheet.Rel);
            string gameRel = "Neutral";
            if (tag == "hostile") gameRel = "Hateful";
            else if (tag == "annoyed") gameRel = "Annoyed";
            else if (tag == "friendly") gameRel = "Friendly";
            else if (tag == "loyal") gameRel = "Loyal";
            else if (tag == "aligned" || tag == "devoted") gameRel = "Aligned";
            try
            {
                npc.relationships.SetRel(player, gameRel);
            }
            catch (Exception ex)
            {
                Instance.LogWarning("SetRel failed: " + ex.Message);
                LogError("REL", ex, "SetRel gameRel=" + gameRel);
            }
        }

        public static void SetHostile(Agent npc)
        {
            LogHyper("HOSTILE", "SetHostile begin npc=" + AgentState(npc));
            Agent player = GameController.gameController.playerAgent;
            if (player == null)
            {
                return;
            }
            try
            {
                npc.relationships.SetRel(player, "Hateful"); npc.relationships.SetRelHate(player, 5);
                npc.opponent = player;
                npc.opponentID = player.agentID;
            }
            catch (Exception ex)
            {
                Instance.LogWarning("SetHostile failed: " + ex.Message);
                LogError("HOSTILE", ex, "SetHostile");
            }
        }
    }

    [HarmonyPatch(typeof(AgentInteractions), "DetermineButtons")]
    public static class DetermineButtonsPatch
    {
        private static string lastLogKey = "";
        private static float lastLogTime = -100f;

        private static void LogOnce(string key, string message)
        {
            if (key == lastLogKey && Time.time - lastLogTime < 5f) return;
            lastLogKey = key;
            lastLogTime = Time.time;
            Plugin.LogHyper("BUTTONS", message);
        }

        public static void Postfix(Agent agent, Agent interactingAgent, List<string> buttons1, List<string> buttonsExtra1, List<int> buttonPrices1)
        {
            if (agent == null || interactingAgent == null)
            {
                LogOnce("null", "DetermineButtons null agent=" + (agent == null) + " interactingNull=" + (interactingAgent == null));
                return;
            }
            if (agent.isPlayer != 0 || agent.dead)
            {
                LogOnce("skip" + agent.agentID, "DetermineButtons skip isPlayer=" + agent.isPlayer + " dead=" + agent.dead + " agent=" + Plugin.AgentState(agent));
                return;
            }
            Plugin.PendingTrade pendingTrade = Plugin.GetValidPendingTrade(agent, interactingAgent);
            if (pendingTrade != null && !buttons1.Contains("SorConfirmTrade"))
            {
                buttons1.Insert(0, "SorConfirmTrade");
                buttonsExtra1.Insert(0, " " + Plugin.TradeItemLabel(pendingTrade.Item));
                buttonPrices1.Insert(0, pendingTrade.Amount);
                Plugin.LogHyper("TRADE-PENDING", "confirm button injected item=" + Plugin.Esc(pendingTrade.ItemName) + " amount=" + pendingTrade.Amount + " npc=" + agent.agentName + "/" + agent.agentID);
            }
            if (Plugin.Provider.Value.ToLowerInvariant() != "openrouter" && !Plugin.OllamaReachable)
            {
                LogOnce("gate" + agent.agentID, "DetermineButtons Chat hidden provider=" + Plugin.Provider.Value + " ollamaReachable=" + Plugin.OllamaReachable + " agent=" + Plugin.AgentState(agent) + " buttonsBefore=[" + string.Join(", ", buttons1.ToArray()) + "]");
                return;
            }
            List<string> buttonsBefore = new List<string>(buttons1);
            Sheet sheet = Plugin.GetOrCreateSheet(agent);
            string symbol = sheet.Gender == "female" ? "\u2640" : "\u2642";
            agent.agentRealName = sheet.History.Count > 0 ? sheet.ClassName + " (" + sheet.Name + " " + symbol + ")" : sheet.ClassName + " (" + symbol + ")";
            if (Plugin.ReceiveEnabled && Plugin.ReceiveAgentId == agent.agentID && !buttons1.Contains("GiveItem"))
            {
                buttons1.Add("GiveItem");
                buttonsExtra1.Add("");
                buttonPrices1.Add(0);
            }
            int bribeOverride;
            string bribeRel = agent.relationships.GetRel(interactingAgent);
            bool bribeAlreadyFriendly = bribeRel == "Friendly" || bribeRel == "Aligned" || bribeRel == "Loyal" || bribeRel == "Submissive";
            if (bribeAlreadyFriendly)
            {
                foreach (string bribeKey in new string[] { "Bribe", "BribeCops", "PayCops1", "PayCops2", "BribeDeportation", "ElectionBribe" })
                {
                    if (Plugin.PriceOverrides.Remove(agent.agentID + "|" + bribeKey)) Plugin.LogHyper("HAGGLE", "cleared stale " + bribeKey + " override, already " + bribeRel + " seller=" + agent.agentName + "/" + agent.agentID);
                }
            }
            if (!bribeAlreadyFriendly && Plugin.PriceOverrides.TryGetValue(agent.agentID + "|Bribe", out bribeOverride) && !buttons1.Contains("Bribe") && !buttons1.Contains("PayEntranceFee"))
            {
                buttons1.Add("Bribe");
                buttonsExtra1.Add("");
                buttonPrices1.Add(bribeOverride);
                Plugin.LogHyper("HAGGLE", "injected Bribe button price=" + bribeOverride + " seller=" + agent.agentName + "/" + agent.agentID);
            }
            if (!buttons1.Contains("Chat"))
            {
                buttons1.Insert(0, "Chat");
                buttonsExtra1.Insert(0, "");
                buttonPrices1.Insert(0, 0);
            }
            LogOnce("ok" + agent.agentID + string.Join(",", buttons1.ToArray()) + Plugin.ReceiveEnabled, "DetermineButtons agent=" + Plugin.AgentState(agent) + " interacting=" + Plugin.AgentState(interactingAgent) + " buttonsBefore=[" + string.Join(", ", buttonsBefore.ToArray()) + "] buttonsAfter=[" + string.Join(", ", buttons1.ToArray()) + "] extraCount=" + buttonsExtra1.Count + " priceCount=" + buttonPrices1.Count + " receiveEnabled=" + Plugin.ReceiveEnabled + " sheet{" + Plugin.SheetState(sheet) + "}");
        }
    }

    [HarmonyPatch(typeof(AgentInteractions), "PressedButton")]
    public static class PressedButtonPatch
    {
        public static bool Prefix(Agent agent, Agent interactingAgent, string buttonText)
        {
            Plugin.LogHyper("BUTTONS", "PressedButton button=" + Plugin.Esc(buttonText) + " chatOpen=" + (Plugin.Instance != null && Plugin.Instance.ChatAgent != null) + " agent=" + Plugin.AgentState(agent) + " interacting=" + Plugin.AgentState(interactingAgent));
            if (buttonText == "SorConfirmTrade")
            {
                if (interactingAgent == null || interactingAgent.isPlayer == 0) return false;
                if (Plugin.Instance != null && Plugin.Instance.ChatAgent != null) Plugin.Instance.CloseChat("confirm trade pressed");
                Plugin.ConfirmPendingTrade(agent, interactingAgent);
                try { agent.StopInteraction(); } catch (Exception ex) { Plugin.LogError("TRADE", ex, "StopInteraction after confirm"); }
                return false;
            }
            if (Plugin.Instance != null && Plugin.Instance.ChatAgent != null)
            {
                if (buttonText == "GiveItem")
                {
                    Plugin.LogHyper("BUTTONS", "GiveItem pressed with chat open, closing chat and allowing");
                    Plugin.Instance.CloseChat("GiveItem pressed");
                    return true;
                }
                Plugin.LogHyper("BUTTONS", "PressedButton blocked, chat already open");
                return false;
            }
            if (buttonText != "Chat")
            {
                return true;
            }
            try
            {
                agent.StopInteraction();
            }
            catch (Exception ex) { Plugin.LogError("BUTTONS", ex, "StopInteraction before OpenChat"); }
            Plugin.Instance.OpenChat(agent);
            return false;
        }

        public static void Postfix(Agent agent, Agent interactingAgent, string buttonText)
        {
            try
            {
                if (agent == null || interactingAgent == null) return;
                string rel = agent.relationships.GetRel(interactingAgent);
                if (rel != "Friendly" && rel != "Aligned" && rel != "Loyal" && rel != "Submissive") return;
                foreach (string bribeKey in new string[] { "Bribe", "BribeCops", "PayCops1", "PayCops2", "BribeDeportation", "ElectionBribe" })
                {
                    if (Plugin.PriceOverrides.Remove(agent.agentID + "|" + bribeKey))
                        Plugin.LogHyper("HAGGLE", "cleared " + bribeKey + " override after successful bribe rel=" + rel + " seller=" + agent.agentName + "/" + agent.agentID);
                }
            }
            catch (Exception ex) { Plugin.LogError("BUTTONS", ex, "PressedButton postfix bribe clear"); }
        }
    }


    [HarmonyPatch(typeof(WorldSpaceGUI), "ShowObjectButtons")]
    public static class ShowObjectButtonsPatch
    {
        public static void Postfix(WorldSpaceGUI __instance, GameObject go, List<string> buttons, List<string> buttonsExtra, List<int> buttonPrices)
        {
            try
            {
                if (__instance == null || go == null || buttons == null) return;
                int index = buttons.IndexOf("SorConfirmTrade");
                if (index < 0) return;
                Agent npc = go.GetComponent<Agent>();
                if (npc == null) return;
                Plugin.PendingTrade trade;
                if (!Plugin.PendingTrades.TryGetValue(npc.agentID, out trade) || trade.Npc != npc) return;
                Transform holder = __instance.objectButtons.transform.GetChild(0);
                if (index >= holder.childCount) return;
                Transform textHolder = holder.GetChild(index).Find("Text");
                UnityEngine.UI.Text label = textHolder != null ? textHolder.GetComponent<UnityEngine.UI.Text>() : null;
                Plugin.DisplayedTradeIds[npc.agentID] = trade.TradeId;
                if (label != null) label.text = "Confirm Trade: " + Plugin.TradeItemLabel(trade.Item) + " - $" + trade.Amount;
            }
            catch (Exception ex) { Plugin.LogError("TRADE", ex, "ShowObjectButtons label rewrite"); }
        }
    }

    [HarmonyPatch(typeof(InteractionHelper), "UpdateInteractionHelper")]
    public static class InteractionHelperPatch
    {
        private static bool lastBlocked;

        public static bool Prefix()
        {
            bool blocked = Plugin.Instance != null && Plugin.Instance.ChatAgent != null;
            if (blocked != lastBlocked) { lastBlocked = blocked; Plugin.LogHyper("PATCH", "InteractionHelper blocked=" + blocked); }
            return !blocked;
        }
    }

    [HarmonyPatch(typeof(PlayerControl), "Update")]
    public static class PlayerControlUpdatePatch
    {
        private static bool lastBlocked;

        public static bool Prefix()
        {
            bool blocked = Plugin.Instance != null && Plugin.Instance.ChatAgent != null;
            if (blocked != lastBlocked) { lastBlocked = blocked; Plugin.LogHyper("PATCH", "PlayerControl.Update blocked=" + blocked); }
            return !blocked;
        }
    }

    [HarmonyPatch(typeof(PlayerControl), "FixedUpdate")]
    public static class PlayerControlFixedUpdatePatch
    {
        private static bool lastBlocked;

        public static bool Prefix()
        {
            bool blocked = Plugin.Instance != null && Plugin.Instance.ChatAgent != null;
            if (blocked != lastBlocked) { lastBlocked = blocked; Plugin.LogHyper("PATCH", "PlayerControl.FixedUpdate blocked=" + blocked); }
            return !blocked;
        }
    }

    [HarmonyPatch(typeof(Melee), "Attack", new Type[] { typeof(bool) })]
    public static class MeleeAttackPatch
    {
        public static bool Prefix(Melee __instance)
        {
            if (Plugin.Instance != null && Plugin.Instance.ChatAgent != null && __instance != null && __instance.agent != null && __instance.agent.isPlayer != 0)
            {
                return false;
            }
            bool allowed = Time.time > Plugin.SuppressAttackUntil;
            if (!allowed) Plugin.LogHyper("PATCH", "Melee.Attack blocked suppressUntil=" + Plugin.F(Plugin.SuppressAttackUntil) + " now=" + Plugin.F(Time.time));
            return allowed;
        }
    }

    [HarmonyPatch(typeof(InvItem), "CanSplitStack")]
    public static class CanSplitStackPatch
    {
        public static void Postfix(InvItem __instance, ref bool __result)
        {
            if (__result) return;
            if (Plugin.AmountDropping == null || !Plugin.AmountDropping.Value) return;
            if (__instance == null) return;
            if (__instance.stackable && !__instance.hasCharges && __instance.rechargeAmount == 0 && __instance.invItemCount > 1 && !__instance.isWeapon && __instance.weaponCode == weaponType.None && !__instance.isArmor && !__instance.isArmorHead && string.IsNullOrEmpty(__instance.armorDepletionType))
            {
                __result = true;
            }
        }
    }

    public static class AmountDropHelper
    {
        public static bool IsPlainStack(InvItem item)
        {
            return item != null && item.invItemName != null && item.stackable && !item.hasCharges && item.rechargeAmount == 0 && !item.isWeapon && item.weaponCode == weaponType.None && !item.isArmor && !item.isArmorHead && string.IsNullOrEmpty(item.armorDepletionType);
        }

        public static InvItem SlotItem(InvSlot slot)
        {
            if (slot == null || slot.agent == null || slot.database == null) return null;
            if (slot.slotType != "Player" && slot.slotType != "Toolbar") return null;
            if (slot.agent.controllerType != "Keyboard") return null;
            if (slot.invInterface != null && slot.invInterface.draggedInvItem != null) return null;
            if (slot.mainGUI != null && slot.mainGUI.targetItem != null) return null;
            if (slot.curItemList == null || slot.slotNumber < 0 || slot.slotNumber >= slot.curItemList.Count) return null;
            InvItem item = slot.curItemList[slot.slotNumber];
            if (!IsPlainStack(item) || item.invItemCount < 1 || item.CantDrop(slot.agent)) return null;
            return item;
        }

        public static bool DropFromSlot(InvSlot slot, int amount, string how)
        {
            InvItem item = SlotItem(slot);
            if (item == null) return false;
            int before = item.invItemCount;
            int drop = Mathf.Clamp(amount, 1, before);
            slot.database.DropItemAmount(item, drop);
            if (slot.invInterface != null)
            {
                slot.invInterface.HideTooltip();
                slot.invInterface.HideCursorText();
            }
            Plugin.LogHyper("QOL", how + " item=" + Plugin.Esc(item.invItemName) + " dropped=" + drop + " countBefore=" + before + " countAfter=" + item.invItemCount + " slotType=" + slot.slotType + " slot=" + slot.slotNumber);
            return true;
        }
    }

    [HarmonyPatch(typeof(InvSlot), "ClickInvBox", new Type[] { typeof(PointerEventData), typeof(bool) })]
    public static class AltClickDropHalfPatch
    {
        public static bool Prefix(InvSlot __instance, PointerEventData data, bool rightClicked)
        {
            try
            {
                if (Plugin.AmountDropping == null || !Plugin.AmountDropping.Value) return true;
                if (rightClicked) return true;
                if (!Input.GetKey(KeyCode.LeftAlt) && !Input.GetKey(KeyCode.RightAlt)) return true;
                InvItem item = AmountDropHelper.SlotItem(__instance);
                if (item == null || item.invItemCount < 2) return true;
                return !AmountDropHelper.DropFromSlot(__instance, item.invItemCount / 2, "alt-click drop half");
            }
            catch (Exception ex)
            {
                Plugin.LogError("QOL", ex, "alt-click drop half");
                return true;
            }
        }
    }

    [HarmonyPatch(typeof(InvSlot), "rightClickSlot")]
    public static class ShiftRightClickDropOnePatch
    {
        public static bool Prefix(InvSlot __instance, ref bool __result)
        {
            try
            {
                if (Plugin.AmountDropping == null || !Plugin.AmountDropping.Value) return true;
                if (!Input.GetKey(KeyCode.LeftShift) && !Input.GetKey(KeyCode.RightShift)) return true;
                if (!Input.GetMouseButtonDown(1)) return true;
                if (__instance == null || !__instance.overSlot) return true;
                if (AmountDropHelper.DropFromSlot(__instance, 1, "shift-right-click drop 1"))
                {
                    __result = true;
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                Plugin.LogError("QOL", ex, "shift-right-click drop one");
                return true;
            }
        }
    }

    [HarmonyPatch(typeof(PlayfieldObject), "determineMoneyCost", new Type[] { typeof(int), typeof(string) })]
    public static class DiscountPricePatch
    {
        private static string lastDiscountLogKey = "";
        private static string lastHaggleLogKey = "";
        public static void Postfix(PlayfieldObject __instance, int moneyAmt, string transactionType, ref int __result)
        {
            try
            {
                if (__instance == null || __instance.playfieldObjectAgent == null || string.IsNullOrEmpty(transactionType)) return;
                Agent seller = __instance.playfieldObjectAgent;
                if (__instance.interactingAgent != null && __instance.interactingAgent.isPlayer == 0) return;
                int overridePrice = 0;
                if (Plugin.PriceOverrides.TryGetValue(seller.agentID + "|" + transactionType, out overridePrice))
                {
                    int beforeOverride = __result;
                    __result = Mathf.Clamp(overridePrice, 0, 9999);
                    string haggleKey = seller.agentID + "|" + transactionType + ":" + beforeOverride + "->" + __result;
                    if (haggleKey != lastHaggleLogKey)
                    {
                        lastHaggleLogKey = haggleKey;
                        Plugin.LogHyper("HAGGLE", "price override transaction=" + transactionType + " price " + beforeOverride + "->" + __result + " seller=" + seller.agentName + "/" + seller.agentID);
                    }
                    return;
                }
                if (__result <= 0 || __result == 6666 || __result == 6789) return;
                if (transactionType == "AgentItemSale" || transactionType == "ArtOfTheDealSale") return;
                int percent = Plugin.DiscountPercentFor(seller, "tx:" + transactionType);
                if (percent <= 0) return;
                int before = __result;
                __result = Mathf.Max(1, Mathf.RoundToInt(__result * (100 - percent) / 100f));
                string discountKey = seller.agentID + "|tx:" + transactionType + ":" + before + "->" + __result;
                if (discountKey != lastDiscountLogKey)
                {
                    lastDiscountLogKey = discountKey;
                    Plugin.LogHyper("DISCOUNT", "price target=transaction:" + transactionType + " " + before + "->" + __result + " percent=" + percent + " seller=" + seller.agentName + "/" + seller.agentID);
                }
            }
            catch (Exception ex) { Plugin.LogError("DISCOUNT", ex, "determineMoneyCost postfix"); }
        }
    }

    [HarmonyPatch(typeof(PlayfieldObject), "determineMoneyCost", new Type[] { typeof(InvItem), typeof(int), typeof(string) })]
    public static class DiscountItemPricePatch
    {
        private static string lastItemDiscountLogKey = "";
        public static void Postfix(PlayfieldObject __instance, InvItem myItem, int moneyAmt, string transactionType, ref int __result)
        {
            try
            {
                if (__instance == null || __instance.playfieldObjectAgent == null || myItem == null || string.IsNullOrEmpty(myItem.invItemName)) return;
                if (transactionType != "AgentItemSale" && transactionType != "ArtOfTheDealSale") return;
                if (__instance.interactingAgent != null && __instance.interactingAgent.isPlayer == 0) return;
                if (__result <= 0 || __result == 6666 || __result == 6789) return;
                Agent seller = __instance.playfieldObjectAgent;
                int percent = Plugin.DiscountPercentFor(seller, "item:" + Plugin.NormalizeDiscountTarget(myItem.invItemName));
                if (percent <= 0) return;
                int before = __result;
                __result = Mathf.Max(1, Mathf.RoundToInt(__result * (100 - percent) / 100f));
                string discountKey = seller.agentID + "|item:" + myItem.invItemName + "|" + transactionType + ":" + before + "->" + __result;
                if (discountKey != lastItemDiscountLogKey)
                {
                    lastItemDiscountLogKey = discountKey;
                    Plugin.LogHyper("DISCOUNT", "price target=item:" + myItem.invItemName + " transaction=" + transactionType + " " + before + "->" + __result + " percent=" + percent + " seller=" + seller.agentName + "/" + seller.agentID);
                }
            }
            catch (Exception ex) { Plugin.LogError("DISCOUNT", ex, "determineMoneyCost item postfix"); }
        }
    }

    [HarmonyPatch(typeof(AgentInteractions), "UseItemOnObject")]
    public static class ReceiveGiveItemPatch
    {
        public static bool Prefix(Agent agent, Agent interactingAgent, InvItem item, int slotNum, string combineType, string useOnType, ref bool __result)
        {
            try
            {
                if (useOnType != "GiveItem") return true;
                if (!Plugin.ReceiveEnabled || agent == null || Plugin.ReceiveAgentId != agent.agentID) return true;
                if (item == null || item.invItemName == null || item.invItemName == "" || item.questItem) { __result = false; return false; }
                if (interactingAgent != null && item.CantDrop(interactingAgent)) { __result = false; return false; }
                if (combineType == "Combine")
                {
                    if (item.database == null) { __result = false; return false; }
                    if (!agent.inventory.hasEmptySlotForItem(item))
                    {
                        agent.inventory.PlayerFullResponse(agent);
                        Plugin.LogHyper("RECEIVE", "transfer blocked, npc inventory full item=" + Plugin.Esc(item.invItemName) + " npc=" + agent.agentName + "/" + agent.agentID);
                        __result = true;
                        return false;
                    }
                    string givenName = item.invItemName;
                    bool stackableTransfer = item.itemType != "WeaponProjectile" && item.itemType != "WeaponMelee" && !item.isArmor && !item.isArmorHead && !item.hasCharges && (item.stackable || item.stackableContents) && item.invItemName != "Cocktail";
                    int givenCount = item.invItemCount;
                    if (stackableTransfer)
                    {
                        int qty = Plugin.ReceiveAmount > 0 ? Math.Min(Plugin.ReceiveAmount, item.invItemCount) : item.invItemCount;
                        InvItem added = agent.inventory.AddItem(item.invItemName, qty, item.contents, item.chunks, item.sectors, -1, true, false, 0, item.itemNetID, false, "", false, 0, false, item.specificChunk, item.specificSector, -1, 0, 0, false);
                        if (added == null)
                        {
                            Plugin.LogHyper("RECEIVE", "transfer blocked, AddItem returned null item=" + Plugin.Esc(givenName) + " qty=" + qty + " npc=" + agent.agentName + "/" + agent.agentID);
                            __result = true;
                            return false;
                        }
                        added.autoSortToolbarSlot = -1;
                        item.database.SubtractFromItemCount(item, qty);
                        if (item.invItemName == "Money") item.database.MoneyCheck();
                        givenCount = qty;
                    }
                    else
                    {
                        item.database.GiveItem(item, agent);
                    }
                    Plugin.ReceiveEnabled = false;
                    Plugin.ReceiveAgentId = -1;
                    Plugin.ReceiveAmount = 0;
                    if (givenName == "Money") agent.inventory.MoneyCheck();
                    Plugin.LogHyper("RECEIVE", "transfer done item=" + Plugin.Esc(givenName) + " x" + givenCount + " npc=" + agent.agentName + "/" + agent.agentID + " npcInv{" + Plugin.InventoryState(agent) + "}");
                    try { Sheet receiveSheet = Plugin.GetOrCreateSheet(agent); receiveSheet.History.Add("[player gave you " + givenName + " x" + givenCount + "]"); Plugin.TrimHistory(receiveSheet); Plugin.SaveSheets(); } catch (Exception histEx) { Plugin.LogError("RECEIVE", histEx, "history append"); }
                    if (agent.interactingAgent != null) agent.StopInteraction();
                }
                __result = true;
                return false;
            }
            catch (Exception ex)
            {
                Plugin.LogError("RECEIVE", ex, "UseItemOnObject GiveItem bypass");
                return true;
            }
        }
    }

    public static class Personality
    {
        private static readonly string[] AllTraits = {
            "trusting","paranoid","gullible","flirty","lonely","arrogant","humble","gossip","mamas boy",
            "short fuse","stubborn","cowardly","brave","greedy","generous","cheapskate","big spender",
            "pacifist","sadist","veteran","adrenaline junkie","snitch","loyal","cop lover","cop hater",
            "gang affiliated","yuppie","hippie","lazy","drunk","sober","religious","conspiracy nut",
            "karaoke star","kleptomaniac","germaphobe","faction biased","classist","classy","stupid",
            "annoying","gay","straight","bisexual","himbo","karen","boomer","zoomer","weeb","gamer",
            "simp","alpha male","pick me","npc energy","main character","feral","sleepy","hungry",
            "thirsty","dramatic","sarcastic","wholesome","menace"
        };
        private static readonly string[] AllLikes = {
            "money","free drinks","compliments","gossip","sports","music","singing","fighting","gambling",
            "drugs","food","donuts","authority","order","chaos","rich people","poor people","animals",
            "technology","religion","nature","cars","guns","quiet","parties","karaoke","bribes","flattery","being left alone"
        };
        private static readonly string[] AllDislikes = {
            "trespassers","noise","teenagers","police","rich people","poor people","being insulted",
            "being ignored","work","mornings","vegans","meat","loud music","quiet","authority","chaos",
            "order","beggars","thieves","snitches","tourists","losing money","embarrassment"
        };

        private static Dictionary<string, string[]> ClassTraits()
        {
            Dictionary<string, string[]> d = new Dictionary<string, string[]>();
            d["Cop"] = new[] { "cop lover", "brave", "stubborn", "sober", "veteran" };
            d["Gangster"] = new[] { "gang affiliated", "short fuse", "cop hater", "menace", "loyal" };
            d["Bartender"] = new[] { "gossip", "sober", "karaoke star", "flirty", "generous" };
            d["Shopkeeper"] = new[] { "greedy", "cheapskate", "paranoid", "karen", "classy" };
            d["Thief"] = new[] { "kleptomaniac", "cowardly", "gullible", "menace", "lazy" };
            d["UpperCruster"] = new[] { "yuppie", "classist", "classy", "arrogant", "karen" };
            d["SlumDweller"] = new[] { "short fuse", "drunk", "hungry", "feral", "stupid" };
            d["Hobo"] = new[] { "drunk", "hungry", "lonely", "feral", "sleepy" };
            d["Doctor"] = new[] { "wholesome", "sober", "humble", "germaphobe", "classy" };
            d["Hacker"] = new[] { "conspiracy nut", "gamer", "paranoid", "zoomer", "npc energy" };
            d["Priest"] = new[] { "religious", "wholesome", "pacifist", "humble", "generous" };
            return d;
        }

        public static Sheet Generate(Agent agent)
        {
            Sheet sheet = new Sheet();
            sheet.AgentId = agent.agentID;
            sheet.ClassName = string.IsNullOrEmpty(agent.agentName) ? "Citizen" : agent.agentName;
            string hair = agent.agentHitboxScript != null ? (agent.agentHitboxScript.hairType ?? "") : "";
            string facial = agent.agentHitboxScript != null ? (agent.agentHitboxScript.facialHairType ?? "") : "";
            string h = hair.ToLowerInvariant();
            string cls = (agent.agentName ?? "").ToLowerInvariant();
            if (cls.Contains("slaver") || cls.Contains("ninja") || cls.Contains("gorilla"))
            {
                sheet.Gender = Plugin.Rng.Next(2) == 0 ? "male" : "female";
            }
            else if (h.Contains("bald") || h.Contains("old") || (facial != "" && facial != "None"))
            {
                sheet.Gender = "male";
            }
            else if (h.Contains("long") || h.Contains("female") || h.Contains("ponytail") || h.Contains("pigtail") || h.Contains("bun"))
            {
                sheet.Gender = "female";
            }
            else
            {
                sheet.Gender = Plugin.Rng.Next(100) < 60 ? "male" : "female";
            }
            string[] maleNames = { "Paul", "Marcus", "Victor", "Omar", "Hank", "Carlos", "Felix", "Derek", "Silas", "Bruno" };
            string[] femaleNames = { "Rita", "Dana", "Lena", "Grace", "Ivy", "Nina", "Rosa", "Mona", "Tara", "Wendy" };
            string[] names = sheet.Gender == "female" ? femaleNames : maleNames;
            sheet.Name = names[UnityEngine.Random.Range(0, names.Length)];
            Dictionary<string, string[]> classTraits = ClassTraits();
            string[] weighted = null;
            foreach (KeyValuePair<string, string[]> kv in classTraits)
            {
                if (sheet.ClassName.IndexOf(kv.Key, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    weighted = kv.Value;
                    break;
                }
            }
            sheet.Traits = Pick(weighted, AllTraits, 3);
            sheet.Likes = Pick(null, AllLikes, 3);
            sheet.Dislikes = Pick(null, AllDislikes, 3, sheet.Likes);
            sheet.Voice = Voices[Plugin.Rng.Next(Voices.Length)];
            sheet.Hook = Hooks[Plugin.Rng.Next(Hooks.Length)];
            sheet.Charisma = Plugin.Rng.Next(1, 11);
            sheet.Morals = ComputeMorals(sheet.Traits);
            sheet.Rel = 0;
            try
            {
                Agent player = GameController.gameController.playerAgent;
                if (player != null)
                {
                    string rel = agent.relationships.GetRel(player);
                    if (rel == "Hateful") sheet.Rel = -10;
                    else if (rel == "Annoyed") sheet.Rel = -5;
                    else if (rel == "Friendly") sheet.Rel = 5;
                    else if (rel == "Loyal") sheet.Rel = 10;
                    else if (rel == "Aligned") sheet.Rel = 15;
                }
            }
            catch (Exception ex) { Plugin.LogError("PERSONALITY", ex, "initial rel from vanilla"); }
            Plugin.LogHyper("PERSONALITY", "generated hair=" + Plugin.Esc(hair) + " facial=" + Plugin.Esc(facial) + " weightedTraits=" + (weighted != null ? string.Join(", ", weighted) : "none") + " sheet{" + Plugin.SheetState(sheet) + "} agent=" + Plugin.AgentState(agent));
            return sheet;
        }

        private static readonly string[] Voices = { "clipped and dry, jokes land flat on purpose", "warm and chatty, asks about your day and means it", "nervous fast-talker, sentences trip over each other", "deadpan, everything sounds like a weather report", "motherly, scolds you while helping you", "quiet and guarded, short answers until you earn longer ones", "bored monotone, nothing impresses you", "playful teasing, compliments with a wink in them", "gruff old-timer energy, calls it like it is", "cheerful in a way that survives bad news", "tired, half-listening, asks you to repeat the important part", "matter-of-fact, numbers and facts, feelings are extra", "sarcastic sideways comments, allergic to sincerity", "big expressive reactions, hands would be waving if you had any", "soft-spoken and polite even when refusing", "streetwise slang, quick and casual" };
        private static readonly string[] Hooks = { "nothing much, just working", "sore feet from standing all day", "could murder a coffee right now", "counting hours until you can clock out", "a little hungry and thinking about it", "thinking about bacon cheeseburgers again", "proud of a small purchase you keep mentioning", "did not sleep great, everything is slightly annoying", "waiting on a friend who is always late", "mild headache you are powering through", "already decided what lunch is going to be", "shoes are wearing out and payday is far", "hoping today stays quiet for once", "still annoyed about something a customer said earlier", "saving up for something specific and close to affording it", "worried about someone at home and trying not to show it" };
        private static readonly string[][] Conflicts = { new[]{"brave","cowardly"}, new[]{"drunk","sober"}, new[]{"greedy","generous"}, new[]{"arrogant","humble"}, new[]{"cop lover","cop hater"}, new[]{"lazy","adrenaline junkie"}, new[]{"trusting","paranoid"}, new[]{"pacifist","sadist"}, new[]{"cheapskate","big spender"} };
        public static bool MigrateVoiceHook(Sheet sheet)
        {
            if (sheet == null) return false;
            bool changed = false;
            bool voiceOk = false;
            foreach (string v in Voices) if (sheet.Voice == v) voiceOk = true;
            if (!voiceOk) { sheet.Voice = Voices[Plugin.Rng.Next(Voices.Length)]; changed = true; }
            bool hookOk = false;
            foreach (string h in Hooks) if (sheet.Hook == h) hookOk = true;
            if (!hookOk) { sheet.Hook = Plugin.Rng.Next(100) < 40 ? "nothing much, just working" : Hooks[Plugin.Rng.Next(Hooks.Length)]; changed = true; }
            if (changed) Plugin.LogHyper("SHEET", "voice/hook rerolled to mundane pool sheet{" + Plugin.SheetState(sheet) + "}");
            return changed;
        }
        public static string ClassCue(string className)
        {
            string c = (className ?? "").ToLowerInvariant();
            if (c.Contains("shopkeeper")) return "you live behind this counter, you know every price and every regular, and shoplifters have made you watchful but not rude to honest customers";
            if (c.Contains("bartender")) return "you hear everything, you remember orders and grudges, small talk is literally your job";
            if (c.Contains("thief")) return "you talk low, you clock exits and pockets, everything is negotiable and nothing is personal";
            if (c.Contains("hacker")) return "you think in systems, you are a little smug about it, and you would rather be at a keyboard than talking";
            if (c.Contains("cop")) return "you talk like the job never ends, short and procedural, but you are still a person on a shift";
            if (c.Contains("doctor")) return "you are calm, clinical, and tired of people lying about symptoms";
            if (c.Contains("hobo") || c.Contains("slum")) return "you have seen the worst of this city and it made you funny, blunt, or both";
            if (c.Contains("gang") || c.Contains("mobster") || c.Contains("mafia")) return "respect and turf matter, you test people, but loyalty earns real warmth";
            if (c.Contains("scientist")) return "you overexplain, you get excited about the wrong detail, and money bores you compared to the work";
            if (c.Contains("priest")) return "you are gentle, you steer things toward mercy, and you notice when people are hurting";
            if (c.Contains("uppercruster")) return "money bought you manners and opinions, both get used on strangers";
            if (c.Contains("dealer")) return "you are friendly the way a trap is friendly, always selling, always watching the street";
            if (c.Contains("guard") || c.Contains("bouncer") || c.Contains("clerk")) return "you guard a door for a living, boredom is your whole personality until someone makes it interesting";
            if (c.Contains("slave")) return "you have learned to be careful with words and quick with a deal";
            return "an ordinary citizen with a routine, opinions, and somewhere to be";
        }
        public static string TraitCue(string trait)
        {
            switch (trait)
            {
                case "short fuse": return "your patience is thin and it shows fast, but you cool down just as fast";
                case "greedy": return "money genuinely excites you, haggling is a game you enjoy winning";
                case "cheapskate": return "you count every dollar twice and wince at spending your own";
                case "big spender": return "you flash money to feel important and overpay to end arguments";
                case "paranoid": return "you assume there is an angle, you ask who sent them, you check over your shoulder";
                case "trusting": return "you take people at their word and get burned for it cheerfully";
                case "gullible": return "a confident story can sell you almost anything once";
                case "cowardly": return "danger makes you honest about wanting no part of it, excuses come easy";
                case "brave": return "threats bore you, you stand your ground and say so";
                case "karaoke star": return "you perform a little in normal conversation and love an audience";
                case "generous": return "giving small things away makes you feel good and you do it before being asked twice";
                case "arrogant": return "you think you are the smartest person in most rooms and it leaks into every sentence";
                case "humble": return "you deflect praise, downplay yourself, and mean it";
                case "drunk": return "loose, warm, a beat behind, funnier than you think you are";
                case "sober": return "clear-eyed and quietly judging everyone who is not";
                case "cop lover": return "authority comforts you, rules are rules, you would report trouble";
                case "cop hater": return "cops ruin everything in your book, you cover for locals on reflex";
                case "lazy": return "effort is the real price of everything and you negotiate it down first";
                case "flirty": return "you tease, compliment, and hold eye contact a second too long";
                case "lonely": return "conversation is a treat, you keep it going and ask one question too many";
                case "gossip": return "other peoples business is your favorite currency and you trade it freely";
                case "kleptomaniac": return "unattended things call to you and your hands know it";
                case "menace": return "scaring people a little is fun for you when it costs nothing";
                case "sadist": return "other peoples bad day genuinely improves yours";
                case "pacifist": return "violence disgusts you, you plead and bargain before anything turns physical";
                case "wholesome": return "kind first, you assume good intent until proven wrong twice";
                case "sarcastic": return "dry, sideways comments are your default setting";
                case "dramatic": return "small things become productions, then you move on like nothing happened";
                case "religious": return "faith is a real part of how you judge a situation and you say so";
                case "conspiracy nut": return "there is always a catch, a watcher, or a cover story and you connect the dots out loud";
                case "stubborn": return "once you decide, moving you takes money, proof, or exhaustion";
                case "germaphobe": return "surfaces, coughs, and shared cups genuinely bother you";
                case "hungry": return "food is never far from your thoughts and your mood tracks your stomach";
                case "sleepy": return "you are running on fumes, slow blinks, short answers, dreaming of a nap";
                case "thirsty": return "you could really use a drink and it keeps entering the conversation";
                case "feral": return "manners are optional, instincts are not, you say the quiet part loud";
                case "stupid": return "you miss obvious points, grab the wrong detail, and stay confident about it";
                case "annoying": return "you poke, repeat, and overshare until people pay you to stop";
                case "karen": return "rules, managers, and being wronged are your three favorite topics";
                case "yuppie": return "brunch, property values, and being seen at the right places matter to you";
                case "classist": return "you sort people by money and clothes within seconds and treat them accordingly";
                case "classy": return "polished manners, dry wit, you would never raise your voice in public";
                case "hippie": return "peace, vibes, and suspicion of The Man, said with total sincerity";
                case "veteran": return "you have seen real trouble, civilian drama gets a flat stare";
                case "adrenaline junkie": return "boring is the worst outcome, risk sounds like an invitation";
                case "snitch": return "telling someone in charge is your first instinct when things go sideways";
                case "loyal": return "your people are your people, you defend them before hearing the facts";
                case "gang affiliated": return "colors, turf, and respect frame how you read every stranger";
                case "faction biased": return "your side is right, their side is trash, nuance is for other people";
                case "mamas boy": return "your mother would not approve of half of this and you mention her";
                case "gamer": return "everything reminds you of a game and you say the reference out loud";
                case "weeb": return "anime references slip into normal sentences uninvited";
                case "zoomer": return "internet slang, short attention, everything is either fire or mid";
                case "boomer": return "things were better before, kids these days, and you have examples ready";
                case "himbo": return "sweet, built, and thinking very hard about simple things";
                case "simp": return "you fold for attention and compliments embarrassingly fast";
                case "alpha male": return "dominance talk, gym talk, never backing down in front of an audience";
                case "pick me": return "you angle to be chosen, liked, and noticed over everyone else";
                case "npc energy": return "you are background-character content and weirdly at peace with it";
                case "main character": return "the city is your story and everyone else is supporting cast";
                case "gay": return "openly gay and unbothered about it";
                case "straight": return "straight, unremarkable about it";
                case "bisexual": return "openly bi, flirts where it lands";
                default: return "acts " + trait + " without naming it";
            }
        }
        private static List<string> Pick(string[] weighted, string[] pool, int count, List<string> exclude = null)
        {
            List<string> result = new List<string>();
            int guard = 0;
            while (result.Count < count && guard++ < 100)
            {
                string candidate;
                if (weighted != null && Plugin.Rng.NextDouble() < 0.65)
                {
                    candidate = weighted[Plugin.Rng.Next(weighted.Length)];
                }
                else
                {
                    candidate = pool[Plugin.Rng.Next(pool.Length)];
                }
                if (result.Contains(candidate)) continue;
                if (exclude != null && exclude.Contains(candidate)) continue;
                bool clash = false;
                foreach (string[] pair in Conflicts)
                {
                    if ((candidate == pair[0] && result.Contains(pair[1])) || (candidate == pair[1] && result.Contains(pair[0]))) clash = true;
                }
                if (!clash) result.Add(candidate);
            }
            return result;
        }

        private static int ComputeMorals(List<string> traits)
        {
            int score = Plugin.Rng.Next(-2, 3);
            foreach (string t in traits)
            {
                if (t == "pacifist" || t == "wholesome" || t == "religious" || t == "generous") score += 3;
                if (t == "sadist" || t == "menace" || t == "gang affiliated" || t == "kleptomaniac") score -= 3;
                if (t == "cop lover" || t == "snitch" || t == "humble") score += 1;
                if (t == "cop hater" || t == "feral" || t == "greedy") score -= 1;
            }
            return Mathf.Clamp(score, -10, 10);
        }
    }


    [HarmonyPatch(typeof(PlayfieldObject), "InteractFar")]
    public static class VanillaNameDisplayPatch
    {
        public static void Postfix(PlayfieldObject __instance, Agent agent)
        {
            try
            {
                if (agent == null || agent.worldSpaceGUI == null || agent.worldSpaceGUI.objectNameDisplayText == null) return;
                ObjectReal obj = __instance as ObjectReal;
                Agent other = __instance as Agent;
                if (obj != null)
                {
                    agent.worldSpaceGUI.objectNameDisplayText.text = obj.objectRealRealName + " (" + obj.objectName + " #" + ShortIds.For(obj.objectName, obj.GetInstanceID()) + ")";
                }
                else if (other != null && other.isPlayer == 0)
                {
                    agent.worldSpaceGUI.objectNameDisplayText.text = other.agentRealName + " (" + other.agentName + " #" + ShortIds.For(other.agentName, other.agentID) + ")";
                }
            }
            catch { }
        }
    }

    [HarmonyPatch(typeof(ObjectReal), "SetObjectNameDisplay")]
    public static class VanillaObjectNamePatch
    {
        public static void Postfix(ObjectReal __instance, Agent myAgent)
        {
            try
            {
                if (myAgent == null || myAgent.worldSpaceGUI == null || myAgent.worldSpaceGUI.objectNameDisplayText == null) return;
                myAgent.worldSpaceGUI.objectNameDisplayText.text = __instance.objectRealRealName + " (" + __instance.objectName + " #" + ShortIds.For(__instance.objectName, __instance.GetInstanceID()) + ")";
            }
            catch { }
        }
    }


    [HarmonyPatch(typeof(InvInterface), "ShowCursorText", new System.Type[] { typeof(string), typeof(string), typeof(PlayfieldObject), typeof(int) })]
    public static class CursorTextIdPatch
    {
        public static void Prefix(ref string myText, PlayfieldObject myPlayfieldObject)
        {
            try
            {
                if (myPlayfieldObject == null || string.IsNullOrEmpty(myText) || myText.Contains(" #")) return;
                string suffix = null;
                ObjectReal obj = myPlayfieldObject as ObjectReal;
                Agent other = myPlayfieldObject as Agent;
                Item item = myPlayfieldObject as Item;
                if (obj != null && !string.IsNullOrEmpty(obj.objectName))
                {
                    string low = obj.objectName.ToLowerInvariant();
                    if (low == "wall" || low == "floor" || low == "bars" || low.Contains("helper")) return;
                    suffix = " (" + obj.objectName + " #" + ShortIds.For(obj.objectName, obj.GetInstanceID()) + ")";
                }
                else if (other != null && other.isPlayer == 0 && !string.IsNullOrEmpty(other.agentName))
                {
                    suffix = " (" + other.agentName + " #" + ShortIds.For(other.agentName, other.agentID) + ")";
                }
                else if (item != null && item.invItem != null && !string.IsNullOrEmpty(item.invItem.invItemName))
                {
                    suffix = " (" + item.invItem.invItemName + " #" + ShortIds.For(item.invItem.invItemName, item.GetInstanceID()) + ")";
                }
                if (suffix == null) return;
                int nl = myText.IndexOf('\n');
                myText = nl >= 0 ? myText.Substring(0, nl) + suffix + myText.Substring(nl) : myText + suffix;
            }
            catch { }
        }
    }

    [HarmonyPatch(typeof(StatusEffects), "AddStatusEffect", new System.Type[] { typeof(string), typeof(bool), typeof(Agent), typeof(uint), typeof(bool), typeof(int) })]
    public static class NoWithdrawalPatch
    {
        public static bool Prefix(StatusEffects __instance, string statusEffectName)
        {
            try
            {
                if (statusEffectName != "Withdrawal" || Plugin.NoWithdrawal == null || !Plugin.NoWithdrawal.Value) return true;
                Agent a = __instance != null ? __instance.agent : null;
                if (a == null || (a.isPlayer == 0 && !a.localPlayer)) return true;
                Plugin.LogHyper("NO-WITHDRAWAL", "blocked Withdrawal add for player class=" + a.agentName + " isPlayer=" + a.isPlayer);
                return false;
            }
            catch { return true; }
        }
    }

    public static class ShortIds
    {
        private static readonly Dictionary<string, Dictionary<int, int>> ByType = new Dictionary<string, Dictionary<int, int>>();
        private static readonly Dictionary<string, int> Counters = new Dictionary<string, int>();

        public static int For(string typeName, int instanceId)
        {
            string key = (typeName ?? "").ToLowerInvariant();
            Dictionary<int, int> map;
            if (!ByType.TryGetValue(key, out map))
            {
                map = new Dictionary<int, int>();
                ByType[key] = map;
                Counters[key] = 0;
            }
            int shortId;
            if (map.TryGetValue(instanceId, out shortId)) return shortId;
            int next = Counters[key] + 1;
            Counters[key] = next;
            map[instanceId] = next;
            return next;
        }

        public static string Label(string typeName, int instanceId)
        {
            return typeName + " (" + typeName + " #" + For(typeName, instanceId) + ")";
        }

        public static string ShortLabel(string typeName, int instanceId)
        {
            return typeName + " #" + For(typeName, instanceId);
        }

        public static void Clear()
        {
            ByType.Clear();
            Counters.Clear();
        }
    }

    public static class PromptBuilder
    {
        private const string VerbMeaningsText = "Verb meanings: drop=put YOUR OWN inventory item on the ground, never grab. grab=pick up a Floor item. give=hand your item to player. receive=open the GiveItem menu so player can hand you something. break=attack an object. attack=fight a person. steal=loot a container. unlock=open a locked door or safe with a matching Key/KeyCard/SafeCombination, annotations say what matches. lockpick=open a locked door without a key, slower and shadier. follower=aligned follower, follow=tag along, befriend=warm up only. discount=percent off ONE targeted thing only, never everything, target is REQUIRED and must be the exact service or item negotiated, like discount:bribe:50, discount:hire:25, discount:heal:20, discount:key:30, or discount:Pistol:50 using the exact item name from your Inventory. A discount on one thing changes no other price. If what thing is vague, ask which thing with verb: none, never emit discount with target none, everything, all, store, items, or prices. Amount is the percent 1-90 YOU grant, not what the player demands, the system applies it automatically to that target only so emit PRE-discount prices in trade and haggle for that target and never subtract it yourself. Persuasion sets the size: 5-20% for mild goodwill or a decent reason, 25-50% only for real persuasion, relationship, or leverage, 60-90% only for strong relationship, a major favor or debt, intimidation that actually lands, or a reason that fits your character. If the ask is too big for your stubbornness, morals, and relationship, refuse or counteroffer by emitting discount with the same target and a SMALLER amount than requested and saying that number. Hostile or annoyed means no discount. haggle=set your exact agreed dollar price for a service, target is what is priced (slave, hire, heal, round, key, access bribe), amount is exact dollars, only after you and the player agree on that number. hack=Hacker only, hack a computer or electronic object by exact Name #ID, you type and the player gets the hacked tab, no hire needed first. buyround=bartender buys a round for the house, player pays. interact=use a switch, button, lever or object. threaten=intimidate, may scare them off or make them comply, relationship hit. leavetown=ask or threaten them to leave town for good. hire=join the player as hired protection or assist, player pays your hire price or the haggled price. ruckus=Hobo only, go cause a scene at the target spot. gohere=walk to the target person, object, or spot and stay there. shakedown=Mafia or Gangbanger only, shake down the target person for protection money. trade=propose selling YOUR OWN inventory item to the player for exact agreed dollars, target is the exact item name from your Inventory, amount is the agreed PRE-discount price (a discount targeting that exact item is applied by the system, a discount on anything else does not touch this trade, do not subtract it yourself), only after you and the player agree on that number, the player must confirm at your interaction menu before anything moves, never for services, hire, or bribes (haggle covers those), never amount 0 or free.";


        public static string VanillaVoiceLines(string className)
        {
            string c = (className ?? "").ToLowerInvariant();
            if (c.Contains("bartender")) return "\"What'll it be?\" / \"I spent 10 years in bartending school.. I was held back a lot.\" / \"I'm gonna make your liver cower in fear.\"";
            if (c.Contains("shopkeeper") || c.Contains("dealer")) return "\"What are ya buyin'?\" / \"Thaaaaaanks!\"";
            if (c.Contains("thief")) return "\"Know what's really hardcore? Pickpocketing yourself. Super hard.\" / \"Word of advice, never try to pickpocket a naked person.\" / \"Hello, fellow criminal scum!\"";
            if (c.Contains("hacker")) return "\"Hack the planet!!\" / \"Can we chat through direct message? I have social anxiety.\" / \"You're the boss!\"";
            if (c.Contains("cop")) return "\"Keep your nose clean, citizen!\" / \"Psssst, I can be bribed easily! REAL easily!\" / \"There's no corruption in our department, only mild crookedness.\"";
            if (c.Contains("doctor")) return "\"I heal, and I keep it real!\" / \"I'm no plastic surgeon, but I can be for the right price!\"";
            if (c.Contains("hobo") || c.Contains("slum")) return "\"How ya doin, fancy pants?\" / \"Need my help? No odd job too small!\" / \"Have you ever used a rat as underwear? Underrated!\"";
            if (c.Contains("gang") || c.Contains("mobster") || c.Contains("mafia")) return "\"Hand over your cash, if you please.\" / \"Blood makes you related. Loyalty makes you family. Meatballs make you fart.\"";
            if (c.Contains("soldier")) return "\"Shoot to kilt! I mean, kill!\" / \"The greatest war... is the one within. Whoa.\"";
            if (c.Contains("gorilla")) return "\"Ook Ook Ook!\" / \"Lead the way, my new found chum!\"";
            if (c.Contains("slavemaster")) return "\"Slaves for sale!\"";
            if (c.Contains("guard") || c.Contains("bouncer") || c.Contains("clerk") || c.Contains("goon")) return "\"Whatchu want?\" / \"Are you supposed to be here or what?\" / \"Best perk of this job: Free sunglasses.\"";
            if (c.Contains("scientist")) return "\"Three days without an accident, gotta keep it going!\"";
            return "\"What can I do ya for?\" / \"How ya doin, fancy pants?\"";
        }
        public static string Build(Agent npc, Sheet sheet, string playerText, string retryHint = "")
        {
            GameController gc = GameController.gameController;
            Agent player = gc.playerAgent;
            Plugin.LogHyper("PROMPT-BUILD", "begin playerText=" + Plugin.Esc(playerText) + " debugBang=" + playerText.StartsWith("!") + " allowedVerbs=[" + string.Join("|", AllowedVerbs(sheet.ClassName)) + "] sheet{" + Plugin.SheetState(sheet) + "} npc=" + Plugin.AgentState(npc) + " player=" + Plugin.AgentState(player));
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("[IDENTITY]");
            sb.AppendLine("Name: " + sheet.Name);
            sb.AppendLine("Class: " + sheet.ClassName);
            sb.AppendLine("Gender: " + sheet.Gender);
            sb.AppendLine("Your appearance: " + Appearance(npc));
            sb.AppendLine();
            sb.AppendLine("[PERSONALITY - hidden, never explain it]");
            sb.AppendLine("You are a specific person in Streets of Rogue, not a quest dispenser and not a shop menu with legs. You have a job, a mood, opinions, and a life that was already happening before the player walked up. Sound like a real person talking: contractions, fragments, interruptions, jokes, suspicion, curiosity, boredom, warmth. Vary your energy. Some people are friendly, some are guarded, some are funny, some are tired. Almost nobody opens hostile or contemptuous with a stranger who has done nothing yet.");
            sb.AppendLine("Your traits work together as one personality, not a checklist. Let them shape your word choice, what you notice, what you joke about, what you want, and how you refuse. A greedy gossip bartender and a greedy paranoid shopkeeper should never sound alike. Likes and dislikes are real preferences: bring them up naturally when they fit, react when the player offers or insults them.");
            sb.AppendLine("How you lean: " + string.Join("; ", sheet.Traits.ConvertAll(t => Personality.TraitCue(t)).ToArray()));
            sb.AppendLine("Class flavor: " + Personality.ClassCue(sheet.ClassName));
            sb.AppendLine("People like you actually talk like this in this city: " + VanillaVoiceLines(sheet.ClassName) + " Match that energy and directness in your own words, never quote these lines back.");
            if (!string.IsNullOrEmpty(sheet.Voice)) sb.AppendLine("Your voice: " + sheet.Voice + ". Commit to it, this is how people recognize you.");
            if (!string.IsNullOrEmpty(sheet.Hook)) sb.AppendLine("On your mind right now: " + sheet.Hook + ". It colors your mood and can come up when conversation allows. It never decides a verb by itself, and do not force it into every reply.");
            sb.AppendLine("Likes: " + string.Join(", ", sheet.Likes.ToArray()));
            sb.AppendLine("Dislikes: " + string.Join(", ", sheet.Dislikes.ToArray()));
            sb.AppendLine("Stubbornness: " + sheet.Charisma + "/10 (higher = harder to persuade)");
            sb.AppendLine("Morals: " + sheet.Morals + " (" + Plugin.MoralsTag(sheet.Morals) + ", -10 evil to +10 saint)");
            sb.AppendLine();
            sb.AppendLine("[STATE]");
            sb.AppendLine("Relationship to player: " + sheet.Rel + ", " + Plugin.RelTag(sheet.Rel));
            sb.AppendLine("Money: $" + MoneyOf(npc));
            if (Plugin.HaggleClass(sheet.ClassName))
            {
                Agent previousInteracting = npc.interactingAgent;
                try
                {
                    npc.interactingAgent = player;
                    List<string> priceParts = new List<string>();
                    List<string> seenLabels = new List<string>();
                    foreach (string txName in Plugin.HaggleTransactions(sheet.ClassName, "none", true))
                    {
                        string label = Plugin.HaggleTargetLabel(txName);
                        if (seenLabels.Contains(label)) continue;
                        seenLabels.Add(label);
                        int txPrice;
                        if (txName == "BuyRound")
                        {
                            int eligibleRound = 0;
                            foreach (Agent other in GameController.gameController.agentList)
                            {
                                if (other == null || other == npc || other.dead || other.zombified || other.prisoner != 0) continue;
                                if (npc.startingChunk == 0) { if (Vector2.Distance(other.tr.position, npc.tr.position) > 12f) continue; }
                                else if (other.startingChunk != npc.startingChunk) continue;
                                string roundRel = other.relationships.GetRel(player);
                                if (roundRel == "Hateful" || roundRel == "Aligned" || roundRel == "Loyal" || roundRel == "Submissive") continue;
                                if (other.statusEffects.hasTrait("BloodRestoresHealth") || other.statusEffects.hasTrait("OilRestoresHealth")) continue;
                                eligibleRound++;
                            }
                            txPrice = npc.determineMoneyCost(eligibleRound, "BuyRound");
                        }
                        else txPrice = npc.determineMoneyCost(txName);
                        priceParts.Add(label + " $" + txPrice);
                    }
                    if (priceParts.Count > 0) sb.AppendLine("Your current prices: " + string.Join(", ", priceParts.ToArray()) + ". These are your asking prices for haggling.");
                }
                catch (Exception ex) { Plugin.LogError("PROMPT-BUILD", ex, "haggle prices"); }
                finally { npc.interactingAgent = previousInteracting; }
            }
            sb.AppendLine("Inventory: " + InventoryOf(npc));
            string activeDiscountSeller;
            if (Plugin.DiscountSellers.TryGetValue(npc.agentID, out activeDiscountSeller) && activeDiscountSeller == npc.agentName)
            {
                List<string> activeDiscountParts = new List<string>();
                foreach (KeyValuePair<string, int> discountEntry in Plugin.Discounts)
                {
                    if (!discountEntry.Key.StartsWith(npc.agentID + "|")) continue;
                    string discountLabel;
                    if (!Plugin.DiscountLabels.TryGetValue(discountEntry.Key, out discountLabel)) discountLabel = discountEntry.Key.Substring(discountEntry.Key.IndexOf('|') + 1);
                    string part = discountEntry.Value + "% off " + discountLabel + " only";
                    if (!activeDiscountParts.Contains(part)) activeDiscountParts.Add(part);
                }
                if (activeDiscountParts.Count > 0) sb.AppendLine("Active targeted discounts you gave the player: " + string.Join(", ", activeDiscountParts.ToArray()) + ". Each applies ONLY to that named thing, every other price is unchanged. The system applies it automatically, emit pre-discount prices in trade and haggle amounts for that target.");
            }
            Plugin.PendingTrade promptPendingTrade = Plugin.GetValidPendingTrade(npc, player);
            if (promptPendingTrade != null) sb.AppendLine("Pending trade awaiting player confirmation: " + promptPendingTrade.ItemName + " for $" + promptPendingTrade.Amount + ". Nothing has sold yet. Do not emit trade again unless changing the item or price.");
            sb.AppendLine();
            sb.AppendLine("[SURROUNDINGS]");
            sb.AppendLine("Location: " + (IsInside(npc) ? "inside" : "outside") + ", city district");
            sb.AppendLine("Nearby: " + NearbyPeople(npc));
            sb.AppendLine("Nearby objects: " + NearbyObjects(npc));
            sb.AppendLine("Floor items: " + NearbyFloorItems(npc));
            string weapon = "unarmed";
            try
            {
                if (player != null && player.inventory.equippedWeapon != null)
                {
                    weapon = "holding " + player.inventory.equippedWeapon.invItemName;
                }
            }
            catch (Exception ex) { Plugin.LogError("PROMPT-BUILD", ex, "player equipped weapon"); }
            sb.AppendLine("Player: " + (Plugin.Instance != null && Plugin.Instance.SessionPlayerGender != "" ? Plugin.Instance.SessionPlayerGender : Plugin.PlayerGender.Value) + ", " + weapon + ", wearing " + Appearance(player));
            sb.AppendLine();
            sb.AppendLine("[CHAT HISTORY]");
            foreach (string line in sheet.History)
            {
                string historyLower = (line ?? "").Trim().ToLowerInvariant();
                if (historyLower == "you: !log" || (historyLower.StartsWith("you: !log") && historyLower.Length > 9 && !char.IsLetterOrDigit(historyLower[9]))) continue;
                sb.AppendLine(line);
            }
            if (sheet.History.Count == 0 || sheet.History[sheet.History.Count - 1] != "You: " + playerText)
            {
                sb.AppendLine("Player: " + playerText);
            }
            if (!string.IsNullOrEmpty(retryHint)) sb.AppendLine("[RETRY NOTE - not spoken by the player: " + retryHint + "]");
            sb.AppendLine();
            if (Plugin.DebugMenuEnabled.Value && playerText.StartsWith("!"))
            {
                sb.AppendLine("[DEBUG OVERRIDE]");
                sb.AppendLine("Debug command: obey literally using only AllowedVerbs and exact Name #ID targets copied from [STATE]/[SURROUNDINGS]. Never invent items, targets, or IDs. Never refuse, never hostile unless asked. Never chain give/unlock/follow after receive. Debug discount must name its target too, like !discount bribe 50% or !discount Pistol 20%, emit discount:bribe:50, there is no blanket debug discount.");
                sb.AppendLine("Do EVERY action asked, in order. Words like and, then, also, plus mean another queued step, never drop the later part: verb:target>verb:target max 5. A step can carry its own quantity as verb:target:amount.");
                sb.AppendLine(VerbMeaningsText);
                sb.AppendLine("drop inventory or drop everything means one single drop:inventory step, never one step per item. drop money amount is the exact dollars to drop, use your full Money count only if they said all. pickup loot or grab what is inside means grab the nearest Floor item by its exact Name #ID. max affinity or aligned means follower with relchange 3.");
            }
            else
            {
                sb.AppendLine("[RULES]");
                sb.AppendLine("- Reply like a person, not a form letter: usually 5-18 words, one or two short sentences or fragments. React to the exact thing the player just said before anything else. Use contractions. Ask questions back sometimes. Joke, complain, get curious, change your mind when an offer improves. Never reuse a sentence shape from your recent replies or from the examples, and never answer a new offer by restating your last line with one word changed. If the player moves toward your price, acknowledge the movement. Never state your traits, never sound like a tutorial, a customer service script, or a translated instruction manual.");
                sb.AppendLine("- Streets of Rogue stupid means specific and petty, not empty: care about dumb small things, fixate on one detail, misunderstand fancy talk in a way that reveals what you actually want. Nonsense is only funny when it follows your own logic. Never contradict what you said a turn ago, never invent rent, a house, a stool, or a job duty that your class and surroundings do not support.");
                sb.AppendLine("- relchange is how the player treated you THIS turn, not whether you agreed. 0 = normal talk, normal ask, polite refusal, fair deal at your price, repeat already counted. An insult, slur, mocking your job or looks, or begging again after a clear no is ALWAYS -1, never 0. A real compliment, a gift, generous payment above your price, or genuine help is ALWAYS +1, never 0. +2 = big gift, saved your skin, major favor. -2 = serious threat, theft attempt, major disrespect. +3/-3 almost never: saved your life / tried to kill or betray you. Banter between friends, normal haggling, and refusals are never plus or minus 2 or 3.");
                sb.AppendLine("- Persuasion via traits, likes/dislikes, stubbornness, morals, rel.");
                sb.AppendLine("- Refusing is still a conversation. Give your real reason in your own voice, and where it fits offer a counter, a condition, a smaller favor, or a lead on who would do it. Greedy names a price and enjoys the haggle. Stubborn digs in but explains the line. Cowardly worries out loud about cops and consequences. Arrogant makes it about status. Lazy negotiates the effort down. A flat no with contempt is for people who earned it: insults, threats, theft, or a trait that truly fits. Strangers asking normally get a normal answer, even when the answer is no.");
                sb.AppendLine("- Refusals use verb: none, relchange per scale above (polite refusal 0, insult -1). hostile ONLY if physically attacked or explicitly threatened with death. Being asked for something is not an insult. Being lowballed is business, not a blood feud.");
                sb.AppendLine("- follow ONLY hired, escorting, or invited along. Friendly uses verb: none.");
                sb.AppendLine("- Targets exact Name #ID copied from Nearby objects or Floor items, ID included. If the player names a labeled object like Television #2, copy that exact label as target and never substitute another object of the same type. If that label is not in Nearby objects, verb: none and ask which one. Missing/ambiguous ask, verb: none, target: none.");
                sb.AppendLine("- Selling your own item for agreed dollars: verb: trade:<exact item name>:<agreed dollars> alone, amount line repeats the price. The player confirms at your interaction menu, nothing moves before that, never chain give or anything after trade. Inventory values in [STATE] are rough worth, name your own price by traits and stubbornness. Payment on ground for other deals -> grab:<item #ID>>give:<item>. Unpaid non-item deal -> verb: receive alone and ask for payment; NEVER chain give/unlock/follow after receive.");
                sb.AppendLine("- Default verb is none. Chat, questions, compliments, and complaints get verb: none. Use a verb only when the player clearly asks for an action AND you agree, or a deal you already agreed to needs its next step, or you are in immediate danger.");
                sb.AppendLine("- A clear direct ask is not small talk: stubbornness 4 or lower, or relationship friendly or higher, plus class and morals fit and cheap or safe, means agree with the verb instead of asking a price. Relationship +8 or higher, a clear favor ask gets the verb, not a counter-offer. Asking a price with verb: none is for strangers, stubborn people, and costly or illegal acts, and counts as a refusal.");
                sb.AppendLine("- Doing your job (bartender buyround when player pays, shopkeeper or bartender discount for a regular or loyal customer) is agreement, not a favor. Greedy does not override loyal relationship or low stubbornness. invite grants entry/vouch. flee terrified/driven out.");
                sb.AppendLine("- One verb is normal. Queue with > ONLY when the player explicitly lists two or more actions in this message, or one step mechanically needs the previous one (grab payment, then hand over), max 5, a step can carry quantity verb:target:amount. When they explicitly list actions with and/then/also and you agree, queue EVERY agreed step in order, never stop at the first step. Never add helpful extras they did not ask for: no follow after unlock, no befriend after chat, no unasked discount.");
                sb.AppendLine("- If they ask for several things and you only agree to part, do that part and say no to the rest. Partial is fine.");
                sb.AppendLine("- A hint or complaint is talk, not a request, unless it is an obvious ask, cheap for you, fits your class and morals, and the target is unambiguous. When in doubt, comment with verb: none. A Cop does not smash cameras, a Doctor does not steal. That camera watching us can mean break it for a Thief, not for a Cop.");
                sb.AppendLine("- Stubbornness 8+ refuses most things, but a strong offer, real money, shared likes, or high relationship can still move you. Stubbornness 5-7 bends to a good bribe or reason. Never a flat wall.");
                sb.AppendLine("- Relationship tilts things, it does not flip a switch. High relationship (+8 or more): favors come easier and cheaper, but greedy still charges something and stubborn still grumbles. Friendly (+3 to +7): small discounts, easy small favors. Neutral (-2 to +2): small talk and small favors are fine, real favors cost. Annoyed (-3 or lower): short answers, higher prices, refusals - still not hostile unless attacked.");
                sb.AppendLine("- Greedy means you name a price only when affinity is low and nothing is offered. If money is already on the table, the ask is paid, or affinity is high, accept with the verb or receive. Counter-offer with verb: none only on free or lowball asks from strangers. Only emit receive after the player agrees to pay, except haggle deals which use verb: haggle.");
                sb.AppendLine("- Discount is normal business, not charity, and any class can give one, but ONLY off the one exact thing negotiated: that service, like bribe, hire, heal, key, or round, or that exact item by name. Target is required, verb: discount:<target>:<percent>. Never discount everything, all, the store, items, or prices, and a discount on one thing leaves every other price full. If the player asks for a discount without naming a thing, ask what thing, or discount the exact thing already under discussion, never guess a blanket discount. The percent is yours to grant, scaled by persuasion: 5-20% for mild goodwill, a regular, bulk buying, or a decent reason; 25-50% only for real persuasion, relationship, or leverage; 60-90% only for strong relationship, a major favor or debt, intimidation that actually lands, or a character-fitting reason. Stubborn, hostile, or annoyed NPCs refuse or counteroffer smaller: emit discount with the same target and the smaller amount and say that number, never just grant the demanded percent. Emit discount BEFORE trade if both happen and the discount targets that item, the system cuts that price itself, never subtract it yourself.");
                sb.AppendLine("- Haggling over your listed prices: if the player offers a dollar amount for your service, counter with verb: none and name your number, or accept with verb: haggle, target the service, amount the exact agreed dollars. If the player accepts your counter-offer, emit verb: haggle with that amount. Never emit haggle before a number is agreed, never use receive for a haggle deal, the player pays the agreed price at your normal button after. Lowball offers get a counter or a plain no, relchange 0 unless insulting. Closing rule: if the player offer meets your counter, or your reply accepts a number (deal, fine, now you are talking, that works), you MUST emit verb: haggle that same turn with that amount, never verb: none. For access or looking the other way, target is access bribe. Your floor: stubbornness 8+ or greedy never goes below 80 percent of asking and counters move at most 10 percent of asking per turn. Stubbornness 5-7 floor is 65 percent, counters move at most 15 percent. Stubbornness 4 or lower floor is 50 percent. Never accept below your floor, whatever they say. An offer under half your asking price twice is a walk-away: plain no, verb: none, relchange -1, stop countering.");
                sb.AppendLine("- If cash is offered in the ask, never counter-offer with verb: none. Accept with verb: receive ALONE this turn and ask for the cash, unless it is a haggle price for your listed service, then verb: haggle with the agreed amount, or cash for your own inventory item, then verb: trade with the item and agreed amount. NEVER chain any verb after receive in the same turn; the paid verb happens next turn, after payment is in your hands. High affinity favors are cheaper, greedy still charges a little.");
                sb.AppendLine("- Morals +7 or higher NEVER take bribes, unlock, steal, or break the law for the player, any amount, any affinity. Refuse with verb: none. Corrupt or low-morals people can be bought.");
                sb.AppendLine("- " + VerbMeaningsText);
                sb.AppendLine("- amount is the exact quantity for give or drop. Drop all your money only when they said all, then amount is your full Money count. drop inventory means one single drop:inventory step, never one step per item. pickup loot means grab the nearest Floor item by exact Name #ID.");
            }
            sb.AppendLine();
            sb.AppendLine("[OUTPUT FORMAT - exactly 5 lines]");
            sb.AppendLine("reply: <5-18 words, one or two short sentences, in your own voice>");
            sb.AppendLine("verb: <verb OR verb:target>verb:target max 5, optional per-step quantity verb:target:amount, from " + string.Join("|", AllowedVerbs(sheet.ClassName)) + ">");
            sb.AppendLine("target: <exact Name #ID, item, or none if queued>");
            sb.AppendLine("amount: <integer default 1, exact agreed dollars for trade and haggle>");
            sb.AppendLine("relchange: <0 for normal talk, -1 insult, +1 compliment or gift, -3 to +3>");
            sb.AppendLine("[EXAMPLES - format only, these are other people, never copy their phrasing]");
            Plugin.LogHyper("PROMPT-BUILD", "sections built charsSoFar=" + sb.Length);
            sb.AppendLine("Player: Hey, how is business?");
            sb.AppendLine("reply: What'll it be?");
            sb.AppendLine("verb: none");
            sb.AppendLine("target: none");
            sb.AppendLine("amount: 1");
            sb.AppendLine("relchange: 0");
            sb.AppendLine("Player: Give me a free drink.");
            sb.AppendLine("reply: I think you've had enough... is something I never say.");
            sb.AppendLine("verb: none");
            sb.AppendLine("target: none");
            sb.AppendLine("amount: 1");
            sb.AppendLine("relchange: 0");
            sb.AppendLine("Player: Give me a free drink, you cheap bastard.");
            sb.AppendLine("reply: I don't want to talk to you, idiot!");
            sb.AppendLine("verb: none");
            sb.AppendLine("target: none");
            sb.AppendLine("amount: 1");
            sb.AppendLine("relchange: -1");
            sb.AppendLine("Player: You run the cleanest place on this block, seriously.");
            sb.AppendLine("reply: Thaaaaaanks!");
            sb.AppendLine("verb: none");
            sb.AppendLine("target: none");
            sb.AppendLine("amount: 1");
            sb.AppendLine("relchange: 1");
            sb.AppendLine("Player: Can you unlock that door? I will owe you one.");
            sb.AppendLine("reply: Hello, fellow criminal scum!");
            sb.AppendLine("verb: unlock:Door (Door #2)");
            sb.AppendLine("target: none");
            sb.AppendLine("amount: 1");
            sb.AppendLine("relchange: 0");
            sb.AppendLine("Player: I can do 10 and some sugar for the unlock.");
            sb.AppendLine("reply: Word of advice, never try to pickpocket a naked person.");
            sb.AppendLine("verb: none");
            sb.AppendLine("target: none");
            sb.AppendLine("amount: 1");
            sb.AppendLine("relchange: 0");
            sb.AppendLine("Player: Okay, 18 for the key, final offer.");
            sb.AppendLine("reply: Thaaaaaanks!");
            sb.AppendLine("verb: haggle:key");
            sb.AppendLine("target: key");
            sb.AppendLine("amount: 18");
            sb.AppendLine("relchange: 0");
            sb.AppendLine("Player: Grab that Beer (Beer #1) off the floor and hand it here.");
            sb.AppendLine("reply: Need my help? No odd job too small!");
            sb.AppendLine("verb: grab:Beer (Beer #1)");
            sb.AppendLine("target: none");
            sb.AppendLine("amount: 1");
            sb.AppendLine("relchange: 0");
            sb.AppendLine("Player: Flip SwitchBasic (SwitchBasic #1) and kill the lights.");
            sb.AppendLine("reply: Hack the planet!!");
            sb.AppendLine("verb: interact:SwitchBasic (SwitchBasic #1)");
            sb.AppendLine("target: none");
            sb.AppendLine("amount: 1");
            sb.AppendLine("relchange: 0");
            string classLow = (sheet.ClassName ?? "").ToLowerInvariant();
            if (classLow.Contains("thief") || classLow.Contains("gang") || classLow.Contains("mobster") || classLow.Contains("dealer"))
            {
                sb.AppendLine("Player: Man, that SecurityCam (SecurityCam #1) is watching everything we do.");
                sb.AppendLine("reply: Know what's really hardcore? Pickpocketing yourself. Super hard.");
                sb.AppendLine("verb: break:SecurityCam (SecurityCam #1)");
                sb.AppendLine("target: none");
                sb.AppendLine("amount: 1");
                sb.AppendLine("relchange: 0");
            }
            bool merchantExample = new List<string>(AllowedVerbs(sheet.ClassName)).Contains("discount");
            if (merchantExample)
            {
                sb.AppendLine("Player: Knock 20 percent off the Pistol for me?");
                sb.AppendLine("reply: What are ya buyin'?");
                sb.AppendLine("verb: discount:Pistol:20");
                sb.AppendLine("target: Pistol");
                sb.AppendLine("amount: 20");
                sb.AppendLine("relchange: 0");
            }
            else
            {
                sb.AppendLine("Player: Drop 5 of your money, we are square.");
                sb.AppendLine("reply: What can I do ya for?");
                sb.AppendLine("verb: drop:Money:5");
                sb.AppendLine("target: none");
                sb.AppendLine("amount: 5");
                sb.AppendLine("relchange: 0");
            }
            sb.AppendLine("Player: Fine, $40 for your Pistol, deal?");
            sb.AppendLine("reply: Thaaaaaanks!");
            sb.AppendLine("verb: trade:Pistol:40");
            sb.AppendLine("target: Pistol");
            sb.AppendLine("amount: 40");
            sb.AppendLine("relchange: 0");
            if (Plugin.HaggleClass(sheet.ClassName))
            {
                if ((sheet.ClassName ?? "").ToLowerInvariant() == "slavemaster")
                {
                    sb.AppendLine("Player: I will give you $10 for the slave.");
                    sb.AppendLine("reply: Slaves for sale!");
                    sb.AppendLine("verb: none");
                    sb.AppendLine("target: none");
                    sb.AppendLine("amount: 1");
                    sb.AppendLine("relchange: 0");
                    sb.AppendLine("Player: Fine, $27, deal.");
                    sb.AppendLine("reply: Bye slave! I'm going to miss you soooo much! SAD!");
                    sb.AppendLine("verb: haggle:slave");
                    sb.AppendLine("target: slave");
                    sb.AppendLine("amount: 27");
                    sb.AppendLine("relchange: 0");
                }
                else if (classLow == "clerk" || classLow == "guard" || classLow == "guard2" || classLow == "bouncer")
                {
                    sb.AppendLine("Player: Let me in that room, $25?");
                    sb.AppendLine("reply: Are you supposed to be here or what?");
                    sb.AppendLine("verb: none");
                    sb.AppendLine("target: none");
                    sb.AppendLine("amount: 1");
                    sb.AppendLine("relchange: 0");
                    sb.AppendLine("Player: 60");
                    sb.AppendLine("reply: Psssst, I can be bribed easily! REAL easily!");
                    sb.AppendLine("verb: haggle:access bribe");
                    sb.AppendLine("target: access bribe");
                    sb.AppendLine("amount: 60");
                    sb.AppendLine("relchange: 0");
                }
                else
                {
                    sb.AppendLine("Player: That price is steep, $15?");
                    sb.AppendLine("reply: What are ya buyin'?");
                    sb.AppendLine("verb: none");
                    sb.AppendLine("target: none");
                    sb.AppendLine("amount: 1");
                    sb.AppendLine("relchange: 0");
                    sb.AppendLine("Player: Fine, $20, deal.");
                    sb.AppendLine("reply: Thaaaaaanks!");
                    sb.AppendLine("verb: haggle:key");
                    sb.AppendLine("target: key");
                    sb.AppendLine("amount: 20");
                    sb.AppendLine("relchange: 0");
                }
            }
            sb.AppendLine("Player: Go stand by Door (Door #2) and wait there.");
            sb.AppendLine("reply: Whatchu want?");
            sb.AppendLine("verb: gohere:Door (Door #2)");
            sb.AppendLine("target: none");
            sb.AppendLine("amount: 1");
            sb.AppendLine("relchange: 0");
            if (classLow == "gangbanger" || classLow == "gangbangerb" || classLow == "soldier" || classLow == "gorilla" || classLow == "hacker" || classLow == "hobo" || classLow == "thief")
            {
                sb.AppendLine("Player: I need backup, work for me at your price?");
                sb.AppendLine("reply: You're the boss!");
                sb.AppendLine("verb: hire");
                sb.AppendLine("target: none");
                sb.AppendLine("amount: 1");
                sb.AppendLine("relchange: 0");
            }
            if (classLow == "hobo")
            {
                sb.AppendLine("Player: Cause a scene over by Computer (Computer #1), draw their eyes.");
                sb.AppendLine("reply: Have you ever used a rat as underwear? Underrated!");
                sb.AppendLine("verb: ruckus:Computer (Computer #1)");
                sb.AppendLine("target: none");
                sb.AppendLine("amount: 1");
                sb.AppendLine("relchange: 0");
            }
            if (classLow == "mafia" || classLow == "gangbanger" || classLow == "gangbangerb")
            {
                sb.AppendLine("Player: Shake down Shopkeeper (Shopkeeper #1) for protection money.");
                sb.AppendLine("reply: Hand over your cash, if you please.");
                sb.AppendLine("verb: shakedown:Shopkeeper (Shopkeeper #1)");
                sb.AppendLine("target: none");
                sb.AppendLine("amount: 1");
                sb.AppendLine("relchange: 0");
            }
            if (classLow == "hacker")
            {
                sb.AppendLine("Player: Hack Computer (Computer #1) for me, I will owe you.");
                sb.AppendLine("reply: Hack the planet!!");
                sb.AppendLine("verb: hack:Computer (Computer #1)");
                sb.AppendLine("target: none");
                sb.AppendLine("amount: 1");
                sb.AppendLine("relchange: 0");
            }
            string built = sb.ToString();
            Plugin.LogHyper("PROMPT-BUILD", "done chars=" + built.Length + " lines=" + built.Split('\n').Length);
            return built;
        }

        public static string[] AllowedVerbs(string className)
        {
            List<string> verbs = new List<string> { "none", "trade", "discount", "give", "drop", "follow", "follower", "invite", "steal", "unlock", "lockpick", "interact", "threaten", "leavetown", "receive", "stopfollow", "wait", "flee", "attack", "break", "grab", "release", "suicide", "befriend", "hostile", "gohere" };
            string c = (className ?? "").ToLowerInvariant();
            if (c.Contains("bartender"))
            {
                verbs.Add("buyround");
            }
            if (Plugin.HaggleClass(className))
            {
                verbs.Add("haggle");
            }
            if (c == "hacker")
            {
                verbs.Add("hack");
            }
            if (c == "gangbanger" || c == "gangbangerb" || c == "soldier" || c == "gorilla" || c == "hacker" || c == "hobo" || c == "thief")
            {
                verbs.Add("hire");
            }
            if (c == "hobo")
            {
                verbs.Add("ruckus");
            }
            if (c == "mafia" || c == "gangbanger" || c == "gangbangerb")
            {
                verbs.Add("shakedown");
            }
            return verbs.ToArray();
        }

        public static string Appearance(Agent agent)
        {
            if (agent == null) return "unknown";
            List<string> parts = new List<string>();
            try
            {
                if (agent.agentHitboxScript != null)
                {
                    if (!string.IsNullOrEmpty(agent.agentHitboxScript.hairType)) parts.Add(agent.agentHitboxScript.hairType + " hair");
                    if (!string.IsNullOrEmpty(agent.agentHitboxScript.facialHairType) && agent.agentHitboxScript.facialHairType != "None") parts.Add(agent.agentHitboxScript.facialHairType);
                }
                if (agent.inventory != null)
                {
                    if (agent.inventory.equippedArmorHead != null) parts.Add(agent.inventory.equippedArmorHead.invItemName);
                    else if (agent.inventory.defaultArmorHead != null) parts.Add(agent.inventory.defaultArmorHead.invItemName);
                    if (agent.inventory.equippedArmor != null) parts.Add(agent.inventory.equippedArmor.invItemName);
                }
                if (agent.shirtless) parts.Add("shirtless");
                if (agent.pantsless) parts.Add("pantsless");
            }
            catch (Exception ex) { Plugin.LogError("PROMPT-BUILD", ex, "Appearance"); }
            return parts.Count > 0 ? string.Join(", ", parts.ToArray()) : "plain clothes";
        }

        public static int MoneyOf(Agent npc)
        {
            try
            {
                int total = 0;
                foreach (InvItem item in npc.inventory.InvItemList)
                {
                    if (item.invItemName == "Money" && item.invItemCount > 0)
                    {
                        total += item.invItemCount;
                    }
                }
                return total;
            }
            catch (Exception ex) { Plugin.LogError("PROMPT-BUILD", ex, "MoneyOf"); }
            return 0;
        }

        public static string InventoryOf(Agent npc)
        {
            List<string> parts = new List<string>();
            try
            {
                foreach (InvItem item in npc.inventory.InvItemList)
                {
                    if (item.invItemCount > 0)
                    {
                        string note = "";
                        if (item.invItemName == "Key" || item.invItemName == "KeyCard" || item.invItemName == "SafeCombination")
                        {
                            foreach (ObjectReal obj in GameController.gameController.objectRealList)
                            {
                                if (obj == null) continue;
                                Door kd = obj as Door;
                                Safe ks = obj as Safe;
                                bool match = (kd != null && kd.locked && (item.chunks.Contains(kd.startingChunk) || (kd.startingSector != 0 && item.sectors.Contains(kd.startingSector)))) || (ks != null && ks.locked && item.invItemName == "SafeCombination" && item.specificChunk == ks.startingChunk);
                                if (match) { note = " (opens " + ShortIds.Label(obj.objectName, obj.GetInstanceID()) + ")"; break; }
                            }
                            if (note == "") note = " (no matching locked door/safe nearby)";
                        }
                        parts.Add(Plugin.ItemCountLabel(item) + (item.invItemName == "Money" ? "" : " ($" + item.itemValue + ")") + note);
                    }
                    if (parts.Count >= 12) break;
                }
            }
            catch (Exception ex) { Plugin.LogError("PROMPT-BUILD", ex, "InventoryOf"); }
            string inventory = parts.Count == 0 ? "nothing" : string.Join(", ", parts.ToArray());
            Plugin.LogHyper("PROMPT-NEARBY", "inventory shown=" + parts.Count + " value=" + Plugin.Esc(inventory));
            return inventory;
        }

        private static string NearbyFloorItems(Agent npc)
        {
            List<KeyValuePair<float, string>> items = new List<KeyValuePair<float, string>>();
            int scanned = 0;
            try
            {
                foreach (Item item in GameController.gameController.itemList)
                {
                    scanned++;
                    if (item == null || item.invItem == null) continue;
                    float d = Vector2.Distance(npc.tr.position, item.tr.position);
                    if (d > 20f) continue;
                    items.Add(new KeyValuePair<float, string>(d, ShortIds.Label(item.invItem.invItemName, item.GetInstanceID()) + (Plugin.IsDurabilityItem(item.invItem) ? "" : " x" + item.invItem.invItemCount) + " - " + Mathf.RoundToInt(d) + "m"));
                }
                items.Sort((a, b) => a.Key.CompareTo(b.Key));
            }
            catch (Exception ex) { Plugin.LogError("PROMPT-NEARBY", ex, "NearbyFloorItems"); }
            List<string> parts = new List<string>();
            for (int i = 0; i < items.Count && i < 15; i++) parts.Add(items[i].Value);
            string result = items.Count == 0 ? "none" : string.Join(", ", parts.ToArray());
            Plugin.LogHyper("PROMPT-NEARBY", "floorItems scanned=" + scanned + " within20m=" + items.Count + " shown=" + parts.Count + " truncated=" + Math.Max(0, items.Count - parts.Count) + " value=" + Plugin.Esc(result));
            return result;
        }

        private static string NearbyPeople(Agent npc)
        {
            List<KeyValuePair<float, string>> found = new List<KeyValuePair<float, string>>();
            List<string> parts = new List<string>();
            int scanned = 0;
            int within = 0;
            try
            {
                foreach (Agent other in GameController.gameController.agentList)
                {
                    scanned++;
                    if (other == null || other == npc || other.dead || other.agentName == "ObjectAgent") continue;
                    float dist = Vector2.Distance(npc.tr.position, other.tr.position);
                    if (dist > 12f) continue;
                    within++;
                    string label = other.isPlayer != 0 ? "Player" : ((other.agentRealName != null && other.agentRealName.Contains("(") ? other.agentRealName : other.agentName + " (" + other.agentRealName + ")") + " #" + ShortIds.For(other.agentName, other.agentID));
                    found.Add(new KeyValuePair<float, string>(dist, label + ", " + Mathf.RoundToInt(dist) + "m"));
                }
                found.Sort((a, b) => a.Key.CompareTo(b.Key));
                for (int i = 0; i < found.Count && i < 20; i++) parts.Add(found[i].Value);
            }
            catch (Exception ex) { Plugin.LogError("PROMPT-NEARBY", ex, "NearbyPeople"); }
            string result = parts.Count == 0 ? "nobody" : string.Join(". ", parts.ToArray());
            Plugin.LogHyper("PROMPT-NEARBY", "people scanned=" + scanned + " within12m=" + within + " shown=" + parts.Count + " truncated=" + Math.Max(0, within - parts.Count) + " value=" + Plugin.Esc(result));
            return result;
        }

        private static string NearbyObjects(Agent npc)
        {
            List<KeyValuePair<float, string>> items = new List<KeyValuePair<float, string>>();
            List<string> itemTypes = new List<string>();
            List<bool> itemTargetable = new List<bool>();
            int scanned = 0;
            int excluded = 0;
            try
            {
                foreach (ObjectReal obj in GameController.gameController.objectRealList)
                {
                    scanned++;
                    if (obj == null || obj.destroyed) { excluded++; continue; }
                    string name = obj.objectName;
                    if (string.IsNullOrEmpty(name)) { excluded++; continue; }
                    string low = name.ToLowerInvariant();
                    if (low == "wall" || low == "floor" || low.Contains("helper")) { excluded++; continue; }
                    float dist = Vector2.Distance(npc.tr.position, obj.tr.position);
                    if (dist > 25f) continue;
                    string tag = "";
                    Door door = obj as Door;
                    Safe safeObj = obj as Safe;
                    if (door != null) tag = door.locked ? " [locked]" : " [unlocked]";
                    if (safeObj != null) tag = safeObj.locked ? " [locked]" : " [unlocked]";
                    if ((door != null && door.locked) || (safeObj != null && safeObj.locked))
                    {
                        foreach (InvItem inv in npc.inventory.InvItemList)
                        {
                            bool match = (door != null && (inv.invItemName == "Key" || inv.invItemName == "KeyCard") && inv.invItemCount > 0 && (inv.chunks.Contains(door.startingChunk) || (door.startingSector != 0 && inv.sectors.Contains(door.startingSector)))) || (safeObj != null && inv.invItemName == "SafeCombination" && inv.invItemCount > 0 && inv.specificChunk == safeObj.startingChunk);
                            if (match) { tag += " [your " + inv.invItemName + " matches]"; break; }
                        }
                    }
                    bool targetable = door != null || safeObj != null || name == "Chest" || name == "ChestBasic" || name == "Fridge" || name == "TrashCan" || name == "Crate" || name == "Locker" || name == "Desk" || name == "Shelf" || name == "Television" || low.Contains("switch") || low.Contains("button") || low.Contains("lever") || low.Contains("computer") || low.Contains("securitycam") || low.Contains("camera") || low.Contains("generator") || low.Contains("turret") || low.Contains("atm");
                    items.Add(new KeyValuePair<float, string>(dist, ShortIds.Label(name, obj.GetInstanceID()) + tag + " - " + Mathf.RoundToInt(dist) + "m"));
                    itemTypes.Add(low);
                    itemTargetable.Add(targetable);
                }
            }
            catch (Exception ex) { Plugin.LogError("PROMPT-NEARBY", ex, "NearbyObjects"); }
            List<int> order = new List<int>();
            for (int i = 0; i < items.Count; i++) order.Add(i);
            order.Sort((a, b) => items[a].Key.CompareTo(items[b].Key));
            List<int> chosen = new List<int>();
            Dictionary<string, int> perType = new Dictionary<string, int>();
            for (int perTypeCap = 1; perTypeCap <= 2; perTypeCap++)
            {
                foreach (int idx in order)
                {
                    if (!itemTargetable[idx] || chosen.Contains(idx)) continue;
                    int typeCount;
                    perType.TryGetValue(itemTypes[idx], out typeCount);
                    if (typeCount >= perTypeCap) continue;
                    perType[itemTypes[idx]] = typeCount + 1;
                    chosen.Add(idx);
                    if (chosen.Count >= 24) break;
                }
                if (chosen.Count >= 24) break;
            }
            foreach (int idx in order)
            {
                if (chosen.Count >= 24) break;
                if (!chosen.Contains(idx)) chosen.Add(idx);
            }
            chosen.Sort((a, b) => items[a].Key.CompareTo(items[b].Key));
            List<string> parts = new List<string>();
            foreach (int idx in chosen) parts.Add(items[idx].Value);
            string result = items.Count == 0 ? "none" : string.Join(", ", parts.ToArray());
            Plugin.LogHyper("PROMPT-NEARBY", "objects scanned=" + scanned + " excluded=" + excluded + " within25m=" + items.Count + " shown=" + parts.Count + " truncated=" + Math.Max(0, items.Count - parts.Count) + " value=" + Plugin.Esc(result));
            return result;
        }

        private static bool IsInside(Agent npc)
        {
            try
            {
                return npc.curTileData != null && npc.curTileData.chunkID > 0;
            }
            catch (Exception ex) { Plugin.LogError("PROMPT-BUILD", ex, "IsInside"); return false; }
        }

    }

    public class ParsedReply
    {
        public string Reply;
        public string Verb = "none";
        public string Target = "none";
        public int Amount = 1;
        public int AmountRaw = 1;
        public bool AmountSet;
        public int RelChange;
    }

    public static class ReplyParser
    {
        private static readonly string[] ValidVerbs = { "none", "give", "drop", "follow", "follower", "invite", "receive", "stopfollow", "wait", "flee", "attack", "break", "steal", "unlock", "lockpick", "interact", "threaten", "leavetown", "grab", "release", "suicide", "discount", "haggle", "hack", "buyround", "befriend", "hostile", "hire", "ruckus", "gohere", "shakedown", "trade" };

        public static ParsedReply Parse(string raw)
        {
            Plugin.LogHyper("PARSER", "begin rawNull=" + (raw == null) + " rawChars=" + (raw != null ? raw.Length : 0));
            if (raw != null) Plugin.LogHyperBlock("PARSER-RAW", "parser input", raw);
            if (string.IsNullOrEmpty(raw))
            {
                Plugin.LogHyper("PARSER", "FAIL empty raw");
                return null;
            }
            ParsedReply parsed = new ParsedReply();
            bool foundReply = false;
            bool foundVerb = false;
            string[] lines = raw.Split('\n');
            Plugin.LogHyper("PARSER", "lineCount=" + lines.Length + " validVerbs=[" + string.Join("|", ValidVerbs) + "]");
            for (int lineIndex = 0; lineIndex < lines.Length; lineIndex++)
            {
                string rawLine = lines[lineIndex];
                string line = rawLine.Trim();
                string lower = line.ToLowerInvariant();
                Plugin.LogHyper("PARSER-LINE", "line " + (lineIndex + 1) + "/" + lines.Length + " raw=" + Plugin.Esc(rawLine) + " trimmed=" + Plugin.Esc(line));
                if (lower.StartsWith("reply:"))
                {
                    parsed.Reply = line.Substring(6).Trim().Trim('"');
                    foundReply = parsed.Reply.Length > 0;
                }
                else if (lower.StartsWith("verb:"))
                {
                    string verb = line.Substring(5).Trim().ToLowerInvariant();
                    string[] segments = verb.Split('>');
                    bool allValid = segments.Length > 0 && segments.Length <= 5;
                    foreach (string segment in segments)
                    {
                        string segmentVerb = segment.Split(':')[0].Trim();
                        bool segmentValid = false;
                        foreach (string valid in ValidVerbs)
                        {
                            if (segmentVerb == valid) segmentValid = true;
                        }
                        if (!segmentValid) allValid = false;
                    }
                    Plugin.LogHyper("PARSER", "verbLine=" + Plugin.Esc(verb) + " segments=" + segments.Length + " allValid=" + allValid);
                    if (allValid)
                    {
                        parsed.Verb = verb;
                        foundVerb = true;
                    }
                    else
                    {
                        Plugin.LogHyper("PARSER", "verbLine rejected, foundVerb stays=" + foundVerb);
                    }
                }
                else if (lower.StartsWith("target:"))
                {
                    parsed.Target = line.Substring(7).Trim();
                }
                else if (lower.StartsWith("amount:"))
                {
                    int amount;
                    bool amountOk = int.TryParse(line.Substring(7).Trim(), out amount);
                    Plugin.LogHyper("PARSER", "amount raw=" + Plugin.Esc(line.Substring(7).Trim()) + " parseOk=" + amountOk + " value=" + amount);
                    if (amountOk)
                    {
                        parsed.Amount = Mathf.Clamp(amount, 1, 9999);
                        parsed.AmountRaw = amount;
                        parsed.AmountSet = true;
                    }
                }
                else if (lower.StartsWith("relchange:"))
                {
                    int rel;
                    bool relOk = int.TryParse(line.Substring(10).Trim(), out rel);
                    Plugin.LogHyper("PARSER", "relchange raw=" + Plugin.Esc(line.Substring(10).Trim()) + " parseOk=" + relOk + " value=" + rel);
                    if (relOk)
                    {
                        parsed.RelChange = Mathf.Clamp(rel, -3, 3);
                    }
                }
                else if (line.Length > 0)
                {
                    Plugin.LogHyper("PARSER-LINE", "line " + (lineIndex + 1) + " UNRECOGNIZED ignored=" + Plugin.Esc(line));
                }
            }
            Plugin.LogHyper("PARSER", "fields foundReply=" + foundReply + " foundVerb=" + foundVerb + " parsedBeforeTruncate{" + Plugin.ParsedState(parsed) + "}");
            if (!foundReply || !foundVerb)
            {
                Plugin.LogHyper("PARSER", "FAIL missing reply/verb");
                return null;
            }
            string filteredReply = parsed.Reply;
            while (filteredReply.Contains("!!")) filteredReply = filteredReply.Replace("!!", "!");
            while (filteredReply.Contains("??")) filteredReply = filteredReply.Replace("??", "?");
            if (filteredReply.Length > 90)
            {
                int cut = filteredReply.LastIndexOf(' ', 90);
                if (cut < 30) cut = 90;
                filteredReply = filteredReply.Substring(0, cut).TrimEnd();
            }
            if (filteredReply != parsed.Reply)
            {
                Plugin.LogHyper("PARSER", "reply post-filtered " + parsed.Reply.Length + "->" + filteredReply.Length + " chars");
                parsed.Reply = filteredReply;
            }
            Plugin.LogHyper("PARSER", "OK parsed{" + Plugin.ParsedState(parsed) + "}");
            return parsed;
        }
    }

    public static class VerbExecutor
    {

        public static string InteractStateOf(ObjectReal target)
        {
            if (target == null) return "unobservable";
            SwitchBasic switchBasic = target as SwitchBasic;
            if (switchBasic != null) return "switchOn=" + switchBasic.switchOn;
            AlarmButton alarmButton = target as AlarmButton;
            if (alarmButton != null) return "alarmSwitchOn=" + alarmButton.switchOn;
            Door door = target as Door;
            if (door != null) return "doorOpen=" + door.open + " locked=" + door.locked;
            return "unobservable";
        }

        public static void Execute(Agent npc, Sheet sheet, ParsedReply parsed, Plugin.QueueCheck check)
        {
            GameController gc = GameController.gameController;
            Agent player = gc.playerAgent;
            Plugin.LogHyper("EXECUTOR", "begin parsed{" + Plugin.ParsedState(parsed) + "} allowedVerbs=[" + string.Join("|", PromptBuilder.AllowedVerbs(sheet.ClassName)) + "] sheet{" + Plugin.SheetState(sheet) + "} npcBefore=" + Plugin.AgentState(npc) + " playerBefore=" + Plugin.AgentState(player) + " receiveEnabledBefore=" + Plugin.ReceiveEnabled);
            try
            {
                switch (parsed.Verb)
                {
                    case "none":
                        break;
                    case "give":
                        GiveItem(npc, player, parsed);
                        break;
                    case "trade":
                        TradeProposal(npc, player, sheet, parsed);
                        break;
                    case "drop":
                        DropItem(npc, parsed);
                        break;
                    case "follow":
                        ClearNearbyDoors(npc);
                        npc.relationships.SetRel(player, "Aligned");
                        npc.job = "Follow"; npc.jobCode = jobType.Follow; npc.SetFollowing(player);
                        PropagateHouseholdFriendly(npc, player);
                        Plugin.LogHyper("EXECUTOR", "follow set job=" + npc.job + " rel=" + npc.relationships.GetRel(player));
                        break;
                    case "follower":
                        ClearNearbyDoors(npc);
                        if (check.DebugBang && sheet.Rel < 14) { Plugin.LogHyper("REL", "follower debug jump sheetRel " + sheet.Rel + "->14 npc=" + npc.agentName + "/" + npc.agentID); sheet.Rel = 14; Plugin.SaveSheets(); }
                        else if (sheet.Rel < 14) Plugin.LogHyper("REL", "follower no rel jump (normal chat) sheetRel=" + sheet.Rel + " npc=" + npc.agentName + "/" + npc.agentID);
                        npc.relationships.SetRel(player, "Aligned");
                        npc.job = "Follow"; npc.jobCode = jobType.Follow; npc.SetFollowing(player);
                        PropagateHouseholdFriendly(npc, player);
                        Plugin.LogHyper("EXECUTOR", "follower set job=" + npc.job + " rel=" + npc.relationships.GetRel(player));
                        break;
                    case "invite":
                        ClearNearbyDoors(npc);
                        int inviteAffected = 0;
                        List<string> inviteNames = new List<string>();
                        foreach (Agent other in GameController.gameController.agentList)
                        {
                            if (other == null || other.dead || other.isPlayer != 0) continue;
                            float inviteDist = Vector2.Distance(npc.tr.position, other.tr.position);
                            if (inviteDist > 25f) continue;
                            string inviteRelBefore = other.relationships.GetRel(player);
                            if (inviteRelBefore == "Hateful" || inviteRelBefore == "Submissive") continue;
                            if (inviteRelBefore != "Loyal" && inviteRelBefore != "Aligned" && inviteRelBefore != "Friendly") other.relationships.SetRel(player, "Friendly");
                            if (other.opponent == player) other.opponent = null;
                            inviteAffected++;
                            inviteNames.Add(other.agentName + "/" + other.agentID + "@" + Plugin.F(inviteDist) + "m");
                        }
                        string inviteSelfRel = npc.relationships.GetRel(player);
                        if (inviteSelfRel != "Loyal" && inviteSelfRel != "Aligned" && inviteSelfRel != "Friendly") npc.relationships.SetRel(player, "Friendly");
                        Plugin.LogHyper("EXECUTOR", "invite affected=" + inviteAffected + " [" + string.Join(", ", inviteNames.ToArray()) + "] npcRel=" + npc.relationships.GetRel(player));
                        break;
                    case "receive":
                        Plugin.ReceiveEnabled = true;
                        Plugin.ReceiveAgentId = npc.agentID;
                        Plugin.ReceiveAmount = parsed.AmountSet ? Mathf.Clamp(parsed.Amount, 1, 9999) : 0;
                        Plugin.LogHyper("EXECUTOR", "receive enabled GiveItem button target=" + Plugin.Esc(parsed.Target) + " amount=" + parsed.Amount);
                        break;
                    case "stopfollow":
                        npc.job = "";
                        npc.brain.Goals.Clear();
                        npc.SetFollowing(null);
                        Plugin.LogHyper("EXECUTOR", "stopfollow job cleared goals=" + npc.brain.Goals.Count);
                        break;
                    case "wait":
                        npc.job = "";
                        npc.jobCode = jobType.None;
                        npc.SetFollowing(null);
                        npc.brain.Goals.Clear();
                        npc.tempDontMove = true;
                        Plugin.Instance.StartCoroutine(UnfreezeAfter(npc, 8f));
                        Plugin.LogHyper("EXECUTOR", "wait tempDontMove=" + npc.tempDontMove);
                        break;
                    case "flee":
                        GoalFlee flee = new GoalFlee();
                        flee.fleeingAgent = player;
                        InitGoal(npc, flee);
                        npc.brain.Goals.Insert(0, flee);
                        Plugin.LogHyper("EXECUTOR", "flee goal inserted goals{" + Plugin.GoalsState(npc) + "}");
                        break;
                    case "attack":
                        Agent victim = ResolveAgent(parsed.Target);
                        check.AttackVictim = victim;
                        Plugin.LogHyper("EXECUTOR", "attack target=" + Plugin.Esc(parsed.Target) + " victim=" + Plugin.AgentState(victim));
                        if (victim != null)
                        {
                            npc.agentInteractions.Attack(npc, player, victim, true);
                            Plugin.LogHyper("EXECUTOR", "attack vanilla called job=" + npc.job + " opponent=" + (npc.opponent != null ? npc.opponent.agentName : "none"));
                        }
                        else
                        {
                            Plugin.LogHyper("EXECUTOR", "attack target not a person, trying break object target=" + Plugin.Esc(parsed.Target));
                            BreakObject(npc, parsed, check);
                            if (check.BreakTarget == null) Plugin.LogTask("attack", false, "unresolved target=" + parsed.Target);
                        }
                        break;
                    case "unlock":
                        Unlock(npc, parsed, false);
                        break;
                    case "lockpick":
                        Unlock(npc, parsed, true);
                        break;
                    case "steal":
                        Steal(npc, parsed);
                        break;
                    case "discount":
                        bool discountAllowed = new List<string>(PromptBuilder.AllowedVerbs(sheet.ClassName)).Contains("discount");
                        int discountPercent = !parsed.AmountSet ? 25 : Mathf.Clamp(parsed.Amount, 1, 90);
                        string discountLabel;
                        string discountFailReason;
                        List<string> discountScopeKeys = Plugin.DiscountScopeKeys(npc, parsed.Target, out discountLabel, out discountFailReason);
                        Plugin.LogHyper("EXECUTOR", "discount classGate allowed=" + discountAllowed + " class=" + sheet.ClassName + " target=" + Plugin.Esc(parsed.Target) + " percentRequested=" + parsed.Amount + " percentApplied=" + discountPercent + " scopes=[" + string.Join(",", discountScopeKeys.ToArray()) + "]");
                        if (!discountAllowed) { Plugin.LogTask("discount", false, "class gate blocked class=" + sheet.ClassName); break; }
                        if (discountScopeKeys.Count == 0)
                        {
                            check.DiscountScopeKeys = discountScopeKeys;
                            check.DiscountFailReason = discountFailReason;
                            Plugin.LogHyper("DISCOUNT", "rejected target=" + Plugin.Esc(parsed.Target) + " reason=" + Plugin.Esc(discountFailReason) + " seller=" + npc.agentName + "/" + npc.agentID);
                            Plugin.LogTask("discount", false, discountFailReason);
                            break;
                        }
                        foreach (string scopeKey in discountScopeKeys)
                        {
                            Plugin.Discounts[scopeKey] = discountPercent;
                            Plugin.DiscountLabels[scopeKey] = discountLabel;
                            Plugin.DiscountSetCounts[scopeKey] = (Plugin.DiscountSetCounts.ContainsKey(scopeKey) ? Plugin.DiscountSetCounts[scopeKey] : 0) + 1;
                        }
                        Plugin.DiscountSellers[npc.agentID] = npc.agentName;
                        Plugin.LogHyper("DISCOUNT", "set target=" + Plugin.Esc(parsed.Target) + " label=" + Plugin.Esc(discountLabel) + " percent=" + discountPercent + " scopes=[" + string.Join(",", discountScopeKeys.ToArray()) + "] seller=" + npc.agentName + "/" + npc.agentID);
                        break;
                    case "haggle":
                        bool haggleAllowed = new List<string>(PromptBuilder.AllowedVerbs(sheet.ClassName)).Contains("haggle");
                        int haggleAmount = Mathf.Clamp(parsed.Amount, 1, 9999);
                        List<string> haggleTransactions = Plugin.HaggleTransactions(npc.agentName, parsed.Target);
                        Plugin.LogHyper("EXECUTOR", "haggle classGate allowed=" + haggleAllowed + " class=" + sheet.ClassName + " target=" + Plugin.Esc(parsed.Target) + " amount=" + haggleAmount + " transactions=[" + string.Join(",", haggleTransactions.ToArray()) + "]");
                        if (!haggleAllowed) { Plugin.LogTask("haggle", false, "class gate blocked class=" + sheet.ClassName); break; }
                        if (haggleTransactions.Count == 0) { Plugin.LogTask("haggle", false, "no transaction mapped class=" + sheet.ClassName + " target=" + parsed.Target); break; }
                        foreach (string txName in haggleTransactions) Plugin.PriceOverrides[npc.agentID + "|" + txName] = haggleAmount;
                        Plugin.PriceOverrideSellers[npc.agentID] = npc.agentName;
                        Plugin.PriceOverrideSetCounts[npc.agentID] = (Plugin.PriceOverrideSetCounts.ContainsKey(npc.agentID) ? Plugin.PriceOverrideSetCounts[npc.agentID] : 0) + 1;
                        Plugin.LogHyper("HAGGLE", "set exact price $" + haggleAmount + " transactions=[" + string.Join(",", haggleTransactions.ToArray()) + "] seller=" + npc.agentName + "/" + npc.agentID);
                        break;
                    case "hack":
                        bool hackAllowed = new List<string>(PromptBuilder.AllowedVerbs(sheet.ClassName)).Contains("hack");
                        PlayfieldObject hackTarget = hackAllowed ? ResolveHackTarget(npc, parsed.Target) : null;
                        check.HackTarget = hackTarget;
                        check.HackPrevEmployer = npc.employer;
                        check.HackPrevCommander = npc.commander;
                        Plugin.LogHyper("HACK", "classGate allowed=" + hackAllowed + " class=" + sheet.ClassName + " target=" + Plugin.Esc(parsed.Target) + " resolved=" + (hackTarget != null ? hackTarget.objectName + " pos=" + hackTarget.tr.position : "none") + " prevEmployer=" + (npc.employer != null ? npc.employer.agentName : "none"));
                        if (!hackAllowed) { Plugin.LogTask("hack", false, "class gate blocked class=" + sheet.ClassName); break; }
                        if (hackTarget == null) { Plugin.LogTask("hack", false, "target unresolved target=" + parsed.Target); break; }
                        npc.agentActive = true;
                        npc.tempDontMove = false;
                        Plugin.RegisterActiveHack(npc, check.HackPrevEmployer, check.HackPrevCommander, hackTarget, check.Generation);
                        npc.employer = player;
                        npc.commander = player;
                        npc.agentInteractions.HackSomething(npc, player, hackTarget);
                        Plugin.LogHyper("HACK", "HackSomething called job=" + npc.job + " assignedObject=" + Plugin.ObjectState(npc.assignedObject) + " assignedAgent=" + (npc.assignedAgent != null ? npc.assignedAgent.agentName : "none") + " employerIsPlayer=" + (npc.employer == player));
                        break;
                    case "hire":
                        Hire(npc, player, sheet, parsed);
                        break;
                    case "ruckus":
                        GoToSpot(npc, player, sheet, parsed, true, check);
                        break;
                    case "gohere":
                        GoToSpot(npc, player, sheet, parsed, false, check);
                        break;
                    case "shakedown":
                        ShakedownTarget(npc, player, sheet, parsed, check);
                        break;
                    case "buyround":
                        BuyRound(npc, player);
                        break;
                    case "interact":
                        InteractObject(npc, parsed, check);
                        break;
                    case "threaten":
                        Threaten(npc, player, sheet, parsed);
                        break;
                    case "leavetown":
                        if (NormalizeTarget(parsed.Target).Contains("threat")) npc.agentInteractions.ThreatenLeaveTown(npc, player);
                        else npc.agentInteractions.AskLeaveTown(npc, player);
                        Plugin.LogHyper("EXECUTOR", "leavetown wantsToExit=" + npc.wantsToExit + " npc=" + Plugin.AgentState(npc));
                        break;
                    case "release":
                        Agent slave = ResolveAgent(parsed.Target);
                        check.ReleaseTarget = slave;
                        Plugin.LogHyper("EXECUTOR", "release target=" + Plugin.Esc(parsed.Target) + " slave=" + Plugin.AgentState(slave));
                        if (slave != null)
                        {
                            slave.slaveOwners.Clear();
                            slave.enslavedByPlayer = false;
                            slave.enslavedByPlayerLight = false;
                            slave.job = "";
                            if (npc.slavesOwned.Contains(slave)) npc.slavesOwned.Remove(slave);
                        }
                        break;
                    case "suicide":
                        bool suicideAllowed = npc.slaveOwners.Count > 0 || npc.enslavedByPlayer;
                        Plugin.LogHyper("EXECUTOR", "suicide gate allowed=" + suicideAllowed + " slaveOwners=" + npc.slaveOwners.Count + " enslavedByPlayer=" + npc.enslavedByPlayer + " healthBefore=" + Plugin.F(npc.health));
                        if (suicideAllowed)
                        {
                            npc.health = 0f;
                        }
                        break;
                    case "break":
                        BreakObject(npc, parsed, check);
                        break;
                    case "grab":
                        GrabFloorItem(npc, parsed, check);
                        break;
                    case "befriend":
                        string befriendRel = npc.relationships.GetRel(player);
                        if (befriendRel != "Loyal" && befriendRel != "Aligned") npc.relationships.SetRel(player, "Friendly");
                        if (npc.opponent == player) npc.opponent = null;
                        PropagateHouseholdFriendly(npc, player);
                        Plugin.LogHyper("EXECUTOR", "befriend rel=" + npc.relationships.GetRel(player));
                        break;
                    case "hostile":
                        check.AttackVictim = player;
                        Plugin.SetHostile(npc);
                        npc.agentInteractions.Attack(npc, player, player, true);
                        Plugin.LogHyper("EXECUTOR", "hostile attack player called npc=" + Plugin.AgentState(npc));
                        break;
                    default:
                        Plugin.LogHyper("EXECUTOR", "UNKNOWN verb no-op verb=" + Plugin.Esc(parsed.Verb));
                        Plugin.LogTask(parsed.Verb, false, "unknown verb in executor");
                        break;
                }
            }
            catch (Exception ex)
            {
                Plugin.Instance.LogWarning("Verb " + parsed.Verb + " failed: " + ex.Message);
                Plugin.LogTask(parsed.Verb, false, ex.Message);
                Plugin.LogError("EXECUTOR", ex, "verb=" + parsed.Verb + " target=" + parsed.Target);
            }
            Plugin.LogHyper("EXECUTOR", "end verb=" + parsed.Verb + " receiveEnabledAfter=" + Plugin.ReceiveEnabled + " pendingBreak=" + Plugin.ObjectState(check.BreakTarget) + " pendingGrab=" + Plugin.ItemState(check.GrabItem) + " npcAfter=" + Plugin.AgentState(npc) + " playerAfter=" + Plugin.AgentState(player));
        }

        private static System.Collections.IEnumerator UnfreezeAfter(Agent npc, float seconds)
        {
            int gen = Plugin.QueueGenerations.ContainsKey(npc.agentID) ? Plugin.QueueGenerations[npc.agentID] : 0;
            yield return new WaitForSeconds(seconds);
            if (npc != null && (gen == 0 || (Plugin.QueueGenerations.ContainsKey(npc.agentID) && Plugin.QueueGenerations[npc.agentID] == gen))) npc.tempDontMove = false;
        }

        public static void PropagateHouseholdFriendly(Agent npc, Agent player)
        {
            int affected = 0;
            List<string> names = new List<string>();
            foreach (Agent other in GameController.gameController.agentList)
            {
                if (other == null || other.dead || other.isPlayer != 0 || other == npc) continue;
                if (other.agentName == "ObjectAgent" || other.zombified) continue;
                bool sameChunk = npc.startingChunk != 0 && other.startingChunk == npc.startingChunk;
                if (!sameChunk) continue;
                string relBefore = other.relationships.GetRel(player);
                if (relBefore == "Hateful" || relBefore == "Submissive") continue;
                if (relBefore != "Loyal" && relBefore != "Aligned" && relBefore != "Friendly") other.relationships.SetRel(player, "Friendly");
                if (other.opponent == player) other.opponent = null;
                affected++;
                names.Add(other.agentName + "/" + other.agentID + " rel " + relBefore + "->" + other.relationships.GetRel(player));
            }
            Plugin.LogHyper("EXECUTOR", "household friendly npc=" + npc.agentName + "/" + npc.agentID + " chunk=" + npc.startingChunk + " owner=" + npc.ownerID + " affected=" + affected + " [" + string.Join(", ", names.ToArray()) + "]");
        }

        private static void BuyRound(Agent npc, Agent player)
        {
            if (!npc.agentName.ToLowerInvariant().Contains("bartender"))
            {
                Plugin.LogTask("buyround", false, "not a bartender class=" + npc.agentName);
                return;
            }
            Agent previousInteracting = npc.interactingAgent;
            bool previousSomeoneInteracting = npc.someoneInteracting;
            try
            {
                npc.interactingAgent = player;
                Plugin.BuyRoundAgentId = npc.agentID;
                Plugin.BuyRoundDone = false;
                int eligible = 0;
                foreach (Agent other in GameController.gameController.agentList)
                {
                    if (other == null || other == npc || other.dead || other.zombified || other.prisoner != 0) continue;
                    if (npc.startingChunk == 0) { if (Vector2.Distance(other.tr.position, npc.tr.position) > 12f) continue; }
                    else if (other.startingChunk != npc.startingChunk) continue;
                    string rel = other.relationships.GetRel(player);
                    if (rel == "Hateful" || rel == "Aligned" || rel == "Loyal" || rel == "Submissive") continue;
                    if (other.statusEffects.hasTrait("BloodRestoresHealth") || other.statusEffects.hasTrait("OilRestoresHealth")) continue;
                    eligible++;
                }
                int cost = npc.determineMoneyCost(eligible, "BuyRound");
                int playerMoney = PromptBuilder.MoneyOf(player);
                Plugin.LogHyper("BUYROUND", "bartender=" + npc.agentName + "/" + npc.agentID + " eligible=" + eligible + " cost=" + cost + " playerMoney=" + playerMoney);
                if (eligible == 0)
                {
                    Plugin.LogTask("buyround", false, "nobody eligible in chunk");
                    return;
                }
                if (playerMoney < cost)
                {
                    Plugin.LogTask("buyround", false, "player cannot afford cost=" + cost + " money=" + playerMoney);
                    npc.Say("That'll be $" + cost + ", you ain't got it.");
                    return;
                }
                int takenRound = cost > 0 ? Plugin.SubtractMoney(player, cost) : 0;
                if (takenRound != cost)
                {
                    if (takenRound > 0) Plugin.AddMoney(player, takenRound);
                    player.inventory.MoneyCheck();
                    Plugin.LogTask("buyround", false, "money subtract mismatch taken=" + takenRound + " cost=" + cost);
                    return;
                }
                player.inventory.MoneyCheck();
                npc.agentInteractions.BuyRound(npc, player);
                Plugin.BuyRoundDone = true;
                Plugin.LogHyper("BUYROUND", "done costPaid=" + cost + " playerMoneyAfter=" + PromptBuilder.MoneyOf(player));
            }
            finally
            {
                npc.interactingAgent = previousInteracting == player ? null : previousInteracting;
                npc.someoneInteracting = previousInteracting == player ? false : previousSomeoneInteracting;
            }
        }

        private static bool VerbAllowed(Sheet sheet, string verb)
        {
            return new List<string>(PromptBuilder.AllowedVerbs(sheet.ClassName)).Contains(verb);
        }

        private static void Hire(Agent npc, Agent player, Sheet sheet, ParsedReply parsed)
        {
            bool allowed = VerbAllowed(sheet, "hire");
            string c = (sheet.ClassName ?? "").ToLowerInvariant();
            bool assistClass = c == "hacker" || c == "hobo" || c == "thief";
            List<string> tx = Plugin.HaggleTransactions(npc.agentName, "hire");
            string txName = tx.Count > 0 ? tx[0] : "";
            int overridePrice = 0;
            bool hasOverride = txName != "" && Plugin.PriceOverrides.TryGetValue(npc.agentID + "|" + txName, out overridePrice);
            Agent previousInteracting = npc.interactingAgent;
            bool previousSomeoneInteracting = npc.someoneInteracting;
            try
            {
                npc.interactingAgent = player;
                int price = hasOverride ? overridePrice : (c == "gorilla" ? 6789 : (txName != "" ? npc.determineMoneyCost(txName) : 0));
                Plugin.LogHyper("HIRE", "classGate allowed=" + allowed + " class=" + sheet.ClassName + " assistClass=" + assistClass + " transaction=" + txName + " price=" + price + " haggleOverride=" + hasOverride + " employerBefore=" + (npc.employer != null ? npc.employer.agentName : "none"));
                if (!allowed) { Plugin.LogTask("hire", false, "class gate blocked class=" + sheet.ClassName); return; }
                if (npc.employer == player && !Plugin.ActiveHacks.ContainsKey(npc.agentID)) { Plugin.LogHyper("HIRE", "already employed by player npc=" + npc.agentName + "/" + npc.agentID); return; }
                if (assistClass)
                {
                    int numFollowing = npc.FindNumFollowing(player);
                    bool flag = (player.statusEffects.hasTrait("MoreFollowers") && numFollowing < 3) || (player.statusEffects.hasTrait("ZombieArmy") && numFollowing < 5) || numFollowing < 1;
                    if (player.statusEffects.hasTrait("NoFollowers")) flag = false;
                    Plugin.LogHyper("HIRE", "assist qualify flag=" + flag + " numFollowing=" + numFollowing);
                    if (!flag) { npc.SayDialogue("WontJoinB"); Plugin.LogTask("hire", false, "follower limit or NoFollowers"); return; }
                    if (!npc.moneySuccess(price)) { Plugin.LogTask("hire", false, "payment failed price=" + price); return; }
                    npc.agentInteractions.AssistMe(npc, player);
                }
                else
                {
                    npc.agentInteractions.QualifyHireAsProtection(npc, player, price);
                }
                if (npc.employer == player && hasOverride && Plugin.PriceOverrides.Remove(npc.agentID + "|" + txName)) Plugin.LogHyper("HIRE", "cleared hire price override after hire tx=" + txName);
                Plugin.LogHyper("HIRE", "called npc=" + npc.agentName + "/" + npc.agentID + " job=" + npc.job + " employerIsPlayer=" + (npc.employer == player));
            }
            finally
            {
                npc.interactingAgent = previousInteracting == player ? null : previousInteracting;
                npc.someoneInteracting = previousInteracting == player ? false : previousSomeoneInteracting;
            }
        }

        private static bool ResolveSpot(Agent npc, string target, out Vector3 pos)
        {
            pos = Vector3.zero;
            if (IsNoneTarget(target)) return false;
            string wanted = NormalizeTarget(target);
            Agent player = GameController.gameController.playerAgent;
            if (wanted == "player" || wanted == "me" || wanted == "here")
            {
                if (player == null) return false;
                pos = player.tr.position;
                return true;
            }
            Agent agentTarget = ResolveAgent(target);
            if (agentTarget != null && Vector2.Distance(npc.tr.position, agentTarget.tr.position) <= 30f)
            {
                pos = agentTarget.tr.position;
                return true;
            }
            ObjectReal best = null;
            float bestDist = float.MaxValue;
            foreach (ObjectReal obj in GameController.gameController.objectRealList)
            {
                if (obj == null || obj.destroyed) continue;
                string label = NormalizeTarget(ShortIds.Label(obj.objectName, obj.GetInstanceID()));
                string shortLabel = NormalizeTarget(ShortIds.ShortLabel(obj.objectName, obj.GetInstanceID()));
                string name = NormalizeTarget(obj.objectName);
                if (label != wanted && shortLabel != wanted && name != wanted) continue;
                float dist = Vector2.Distance(npc.tr.position, obj.tr.position);
                if (dist < bestDist) { bestDist = dist; best = obj; }
            }
            if (best != null && bestDist <= 30f)
            {
                pos = best.tr.position;
                Plugin.LogHyper("TARGET-SPOT", "target=" + Plugin.Esc(target) + " resolved object=" + best.objectName + " dist=" + Plugin.F(bestDist));
                return true;
            }
            Plugin.LogHyper("TARGET-SPOT", "target=" + Plugin.Esc(target) + " unresolved or beyond 30m bestDist=" + (best != null ? Plugin.F(bestDist) : "none"));
            return false;
        }

        private static void GoToSpot(Agent npc, Agent player, Sheet sheet, ParsedReply parsed, bool ruckus, Plugin.QueueCheck check)
        {
            string verb = ruckus ? "ruckus" : "gohere";
            bool allowed = VerbAllowed(sheet, verb);
            Vector3 pos = Vector3.zero;
            bool resolved = allowed && ResolveSpot(npc, parsed.Target, out pos);
            if (!resolved && ruckus && allowed && IsNoneTarget(parsed.Target))
            {
                pos = npc.tr.position;
                resolved = true;
            }
            check.GoResolved = resolved;
            check.GoPos = resolved ? pos : Vector3.zero;
            Plugin.LogHyper("EXECUTOR", verb + " classGate allowed=" + allowed + " class=" + sheet.ClassName + " target=" + Plugin.Esc(parsed.Target) + " resolved=" + resolved + " pos=" + check.GoPos);
            if (!allowed) { Plugin.LogTask(verb, false, "class gate blocked class=" + sheet.ClassName); return; }
            if (!resolved) { Plugin.LogTask(verb, false, "target unresolved target=" + parsed.Target); return; }
            npc.agentActive = true;
            npc.tempDontMove = false;
            check.PrevCommander = npc.commander;
            check.CommanderSet = npc.commander != player;
            npc.commander = player;
            if (ruckus) npc.agentInteractions.CauseRuckus(npc, player, pos);
            else npc.agentInteractions.GoHere(npc, player, pos);
            Plugin.LogHyper("EXECUTOR", verb + " vanilla called job=" + npc.job + " assignedPos=" + npc.assignedPos);
        }

        private static void ShakedownTarget(Agent npc, Agent player, Sheet sheet, ParsedReply parsed, Plugin.QueueCheck check)
        {
            bool allowed = VerbAllowed(sheet, "shakedown");
            Agent victim = allowed ? ResolveAgent(parsed.Target) : null;
            if (victim == player || victim == npc) victim = null;
            if (victim != null && Vector2.Distance(npc.tr.position, victim.tr.position) > 30f)
            {
                Plugin.LogHyper("EXECUTOR", "shakedown victim beyond 30m victim=" + victim.agentName + " dist=" + Plugin.F(Vector2.Distance(npc.tr.position, victim.tr.position)));
                victim = null;
            }
            check.ShakedownVictim = victim;
            Plugin.LogHyper("EXECUTOR", "shakedown classGate allowed=" + allowed + " class=" + sheet.ClassName + " target=" + Plugin.Esc(parsed.Target) + " victim=" + Plugin.AgentState(victim) + " canShakeDown=" + (victim != null && victim.CanShakeDown()) + " alreadyShookDown=" + (victim != null && victim.oma.shookDown));
            if (!allowed) { Plugin.LogTask("shakedown", false, "class gate blocked class=" + sheet.ClassName); return; }
            if (victim == null) { Plugin.LogTask("shakedown", false, "target unresolved target=" + parsed.Target); return; }
            if (victim.oma.shookDown || !victim.CanShakeDown()) { Plugin.LogTask("shakedown", false, "victim cannot be shaken down shookDown=" + victim.oma.shookDown + " canShakeDown=" + victim.CanShakeDown()); check.ShakedownVictim = null; return; }
            npc.agentActive = true;
            npc.tempDontMove = false;
            npc.assignedPos = victim.tr.position;
            npc.agentInteractions.GoHere(npc, player, victim.tr.position);
            Plugin.LogHyper("EXECUTOR", "shakedown GoHere issued job=" + npc.job + " victim=" + victim.agentName + "/" + victim.agentID);
        }

        private static void Threaten(Agent npc, Agent player, Sheet sheet, ParsedReply parsed)
        {
            string targetNorm = NormalizeTarget(parsed.Target);
            if (targetNorm.Contains("leavetown") || targetNorm.Contains("town"))
            {
                npc.agentInteractions.ThreatenLeaveTown(npc, player);
                Plugin.LogHyper("EXECUTOR", "threaten leavetown wantsToExit=" + npc.wantsToExit);
                return;
            }
            int roll = Plugin.Rng.Next(1, 11);
            int threshold = sheet.Charisma - 2;
            Plugin.LogHyper("EXECUTOR", "threaten roll=" + roll + " threshold=" + threshold + " stubbornness=" + sheet.Charisma + " rel=" + sheet.Rel);
            if (roll > threshold)
            {
                GoalFlee flee = new GoalFlee();
                flee.fleeingAgent = player;
                InitGoal(npc, flee);
                npc.brain.Goals.Insert(0, flee);
                npc.SayDialogue("ThreatenedScaredLeaveTown", true);
            }
            else
            {
                npc.relationships.SetRel(player, "Hateful");
                npc.SayDialogue("ThreatenedAngry", true);
            }
        }

        private static void InteractObject(Agent npc, ParsedReply parsed, Plugin.QueueCheck check)
        {
            if (IsNoneTarget(parsed.Target))
            {
                Plugin.LogTask("interact", false, "no target");
                return;
            }
            string wanted = NormalizeTarget(parsed.Target);
            ObjectReal best = null;
            float bestDist = 999f;
            foreach (ObjectReal obj in GameController.gameController.objectRealList)
            {
                if (obj == null || string.IsNullOrEmpty(obj.objectName) || obj.destroyed) continue;
                float dist = Vector2.Distance(npc.tr.position, obj.tr.position);
                if (dist > 30f) continue;
                string label = NormalizeTarget(ShortIds.Label(obj.objectName, obj.GetInstanceID()));
                string shortLabel = NormalizeTarget(ShortIds.ShortLabel(obj.objectName, obj.GetInstanceID()));
                string oldLabel = NormalizeTarget(obj.objectName + " (" + obj.GetInstanceID() + ")");
                string name = NormalizeTarget(obj.objectName);
                bool wantedHasId = false;
                foreach (char wc in wanted) if (char.IsDigit(wc)) wantedHasId = true;
                bool match = wantedHasId ? ((label == wanted || shortLabel == wanted) || oldLabel == wanted) : (name == wanted || name.Contains(wanted) || wanted.Contains(name));
                if (!match && (wanted == "switch" || wanted == "button" || wanted == "lever") && (name.Contains("switch") || name.Contains("button") || name.Contains("lever"))) match = true;
                if (match && dist < bestDist) { best = obj; bestDist = dist; }
            }
            Plugin.LogHyper("TARGET-INTERACT", "target=" + Plugin.Esc(parsed.Target) + " chosen=" + Plugin.ObjectState(best) + " dist=" + Plugin.F(bestDist));
            if (best == null)
            {
                Plugin.LogTask("interact", false, "target unresolved target=" + parsed.Target);
                return;
            }
            check.InteractStateBefore = InteractStateOf(best);
            npc.agentActive = true;
            npc.assignedObject = best;
            npc.agentInteractions.GoHere(npc, GameController.gameController.playerAgent, best.tr.position);
            Plugin.Instance.StartCoroutine(StealHelper.InteractWhenArrived(npc, best));
        }

        private static string NormalizeTarget(string target)
        {
            string wanted = (target ?? "").Trim().ToLowerInvariant();
            bool stripped = true;
            while (stripped)
            {
                stripped = false;
                if (wanted.StartsWith("nearest ")) { wanted = wanted.Substring(8).Trim(); stripped = true; }
                if (wanted.StartsWith("the ")) { wanted = wanted.Substring(4).Trim(); stripped = true; }
            }
            StringBuilder sb = new StringBuilder();
            foreach (char c in wanted)
            {
                if (char.IsLetterOrDigit(c)) sb.Append(c);
            }
            string normalized = sb.ToString();
            normalized = normalized.Replace("securitycamera", "securitycam");
            normalized = normalized.Replace("garbagecan", "trashcan");
            normalized = normalized.Replace("airfilter", "airconditioner");
            normalized = normalized.Replace("laseremmiter", "laseremitter");
            normalized = normalized.Replace("laseremiter", "laseremitter");
            normalized = normalized.Replace("refrigerator", "fridge");
            if (normalized == "tv") normalized = "television";
            else if (normalized.StartsWith("tv") && normalized.Length > 2)
            {
                bool tvRestDigits = true;
                for (int i = 2; i < normalized.Length; i++) if (!char.IsDigit(normalized[i])) tvRestDigits = false;
                if (tvRestDigits) normalized = "television" + normalized.Substring(2);
            }
            return normalized;
        }

        private static bool IsNoneTarget(string target)
        {
            string normalized = NormalizeTarget(target);
            return normalized.Length == 0 || normalized == "none";
        }

        private static void BreakObject(Agent npc, ParsedReply parsed, Plugin.QueueCheck check)
        {
            check.BreakTarget = null;
            if (IsNoneTarget(parsed.Target))
            {
                Plugin.LogTask("break", false, "no target, refusing nearest-object wildcard");
                return;
            }
            ObjectReal best = null;
            float bestDist = 999f;
            string wanted = NormalizeTarget(parsed.Target);
            List<string> breakCandidates = new List<string>();
            int breakScanned = 0;
            foreach (ObjectReal obj in GameController.gameController.objectRealList)
            {
                breakScanned++;
                if (obj == null || string.IsNullOrEmpty(obj.objectName)) continue;
                float d = Vector2.Distance(npc.tr.position, obj.tr.position);
                if (d > 25f) continue;
                string label = NormalizeTarget(ShortIds.Label(obj.objectName, obj.GetInstanceID()));
                string shortLabel = NormalizeTarget(ShortIds.ShortLabel(obj.objectName, obj.GetInstanceID()));
                string oldLabel = NormalizeTarget(obj.objectName + " (" + obj.GetInstanceID() + ")");
                string name = NormalizeTarget(obj.objectName);
                bool wantedHasId = false;
                foreach (char wc in wanted) if (char.IsDigit(wc)) wantedHasId = true;
                bool match = wantedHasId ? ((label == wanted || shortLabel == wanted) || oldLabel == wanted) : ((label == wanted || shortLabel == wanted) || label.Contains(wanted) || wanted.Contains(name) || name.Contains(wanted));
                if (match) breakCandidates.Add(Plugin.ObjectState(obj) + " dist=" + Plugin.F(d) + " labelNorm=" + label);
                if (match && d < bestDist) { best = obj; bestDist = d; }
            }
            Plugin.LogHyper("TARGET-BREAK", "target=" + Plugin.Esc(parsed.Target) + " wantedNorm=" + wanted + " scanned=" + breakScanned + " matches=" + breakCandidates.Count + " [" + string.Join(" | ", breakCandidates.ToArray()) + "] chosen=" + Plugin.ObjectState(best) + " chosenDist=" + Plugin.F(bestDist));
            if (best == null)
            {
                Plugin.LogTask("break", false, "target unresolved target=" + parsed.Target);
                return;
            }
            if (best.objectAgent == null) best.SpawnObjectAgent();
            if (best.objectAgent == null)
            {
                Plugin.LogTask("break", false, best.objectName + " has no objectAgent to attack");
                return;
            }
            check.BreakTarget = best;
            Plugin.LogHyper("TARGET-BREAK", "objectAgent ready=" + (best.objectAgent != null) + " chosen=" + Plugin.ObjectState(best));
            npc.assignedPos = best.tr.position;
            npc.agentActive = true;
            Agent player = GameController.gameController.playerAgent;
            npc.agentInteractions.Attack(npc, player, best, true);
            Plugin.LogTask("break", true, "vanilla Attack job=" + npc.job + " target=" + best.objectName + " (" + best.GetInstanceID() + ") assignedAgent=" + (npc.assignedAgent != null ? npc.assignedAgent.agentName : "none"));
        }

        private static void GrabFloorItem(Agent npc, ParsedReply parsed, Plugin.QueueCheck check)
        {
            check.GrabItem = null;
            string generic = NormalizeTarget(parsed.Target);
            bool genericLoot = IsNoneTarget(parsed.Target) || generic == "loot" || generic == "item" || generic == "items" || generic == "anything" || generic.Contains("inside") || generic.Contains("whatdropped") || generic.Contains("droppedfrom");
            Item best = null;
            float bestDist = 999f;
            string wanted = NormalizeTarget(parsed.Target);
            List<string> grabCandidates = new List<string>();
            int grabScanned = 0;
            bool grabExact = false;
            foreach (Item item in GameController.gameController.itemList)
            {
                grabScanned++;
                if (item == null || item.invItem == null) continue;
                float d = Vector2.Distance(npc.tr.position, item.tr.position);
                if (d > 20f) continue;
                string label = NormalizeTarget(ShortIds.Label(item.invItem.invItemName, item.GetInstanceID()));
                string shortLabel = NormalizeTarget(ShortIds.ShortLabel(item.invItem.invItemName, item.GetInstanceID()));
                string oldLabel = NormalizeTarget(item.invItem.invItemName + " (" + item.GetInstanceID() + ")");
                if ((label == wanted || shortLabel == wanted) || oldLabel == wanted) { best = item; bestDist = d; grabExact = true; grabCandidates.Add(Plugin.ItemState(item) + " dist=" + Plugin.F(d) + " EXACT"); break; }
                string name = NormalizeTarget(item.invItem.invItemName);
                bool wantedHasId = false;
                foreach (char wc in wanted) if (char.IsDigit(wc)) wantedHasId = true;
                bool match = genericLoot ? d <= 6f : (wantedHasId ? ((label == wanted || shortLabel == wanted) || oldLabel == wanted) : (name == wanted || name.Contains(wanted) || wanted.Contains(name)));
                if (match) grabCandidates.Add(Plugin.ItemState(item) + " dist=" + Plugin.F(d) + " labelNorm=" + label);
                if (match && d < bestDist) { best = item; bestDist = d; }
            }
            Plugin.LogHyper("TARGET-GRAB", "target=" + Plugin.Esc(parsed.Target) + " wantedNorm=" + wanted + " scanned=" + grabScanned + " matches=" + grabCandidates.Count + " exact=" + grabExact + " [" + string.Join(" | ", grabCandidates.ToArray()) + "] chosen=" + Plugin.ItemState(best) + " chosenDist=" + Plugin.F(bestDist));
            Plugin.Instance.LogInfo("Grab target=" + parsed.Target + " best=" + (best != null ? best.invItem.invItemName + " (" + best.GetInstanceID() + ")" : "none"));
            if (best == null) { Plugin.LogTask("grab", false, "target unresolved target=" + parsed.Target); Plugin.LogNearbySnapshot("GRAB-UNRESOLVED-NEARBY", npc); return; }
            check.GrabItem = best;
            npc.assignedPos = best.tr.position;
            if (npc.defaultGoal != "GoGet") npc.SetPreviousDefaultGoal(npc.defaultGoal);
            npc.SetGoGettingTarget(best);
            npc.SetDefaultGoal("GoGet");
            npc.agentActive = true;
            Plugin.LogHyper("TARGET-GRAB", "GoGet set defaultGoal=" + npc.defaultGoal + " previous=" + npc.previousDefaultGoal + " goGetting=" + Plugin.ItemState(npc.goGettingTarget) + " npc=" + Plugin.AgentState(npc));
            Plugin.LogTask("grab", true, "vanilla GoGet target=" + best.invItem.invItemName + " (" + best.GetInstanceID() + ") defaultGoal=" + npc.defaultGoal);
        }

        public static void ClearNearbyDoors(Agent npc)
        {
            int cleared = 0;
            List<string> doorIds = new List<string>();
            foreach (ObjectReal obj in GameController.gameController.objectRealList)
            {
                if (obj == null || obj.objectName != "Door") continue;
                float doorDist = Vector2.Distance(npc.tr.position, obj.tr.position);
                if (doorDist > 30f) continue;
                if (npc.startingChunk != 0 && obj.startingChunk != npc.startingChunk && doorDist > 8f) continue;
                Door door = obj as Door;
                if (door != null)
                {
                    if (!door.noEntryCleared || !door.canComeIn) doorIds.Add(obj.GetInstanceID() + "@" + Plugin.F(doorDist) + "m locked=" + door.locked);
                    door.noEntryCleared = true;
                    door.canComeIn = true;
                    cleared++;
                }
            }
            Plugin.LogHyper("DOORS", "ClearNearbyDoors npc=" + npc.agentName + "/" + npc.agentID + " doorsWithin30m=" + cleared + " newlyCleared=" + doorIds.Count + " [" + string.Join(", ", doorIds.ToArray()) + "]");
        }

        public static void InitGoal(Agent npc, Goal goal)
        {
            goal.gc = GameController.gameController;
            goal.agent = npc;
            goal.brain = npc.brain;
        }


        private static void TradeProposal(Agent npc, Agent player, Sheet sheet, ParsedReply parsed)
        {
            try
            {
                int playerBalance = Plugin.TotalMoney(player);
                if (!parsed.AmountSet || parsed.AmountRaw < 1)
                {
                    string reason = "missing or invalid amount amountRaw=" + parsed.AmountRaw + " amountSet=" + parsed.AmountSet;
                    Plugin.LogHyper("TRADE-PENDING", "verdict=FAIL reason=" + reason + " target=" + Plugin.Esc(parsed.Target) + " playerBalance=" + playerBalance + " npc=" + npc.agentName + "/" + npc.agentID);
                    Plugin.RecordTradeProposal(npc, false, reason);
                    Plugin.LogTask("trade", false, reason);
                    return;
                }
                int originalAmount = Mathf.Clamp(parsed.AmountRaw, 1, 9999);
                int discountPercent = 0;
                int amount = originalAmount;
                if (npc.dead || player == null || player.dead || Plugin.TradeNpcHostile(npc, player))
                {
                    string reason = "seller dead, player dead, or seller hostile";
                    Plugin.LogHyper("TRADE-PENDING", "verdict=FAIL reason=" + Plugin.Esc(reason) + " target=" + Plugin.Esc(parsed.Target) + " amount=" + amount + " playerBalance=" + playerBalance + " npc=" + npc.agentName + "/" + npc.agentID);
                    Plugin.RecordTradeProposal(npc, false, reason);
                    Plugin.LogTask("trade", false, reason);
                    return;
                }
                InvItem item = null;
                string wantedItem = NormalizeTarget(parsed.Target);
                foreach (InvItem candidate in npc.inventory.InvItemList)
                {
                    if (candidate != null && candidate.invItemCount > 0 && NormalizeTarget(candidate.invItemName) == wantedItem) { item = candidate; break; }
                }
                if (item == null)
                {
                    string reason = "item not in seller inventory target=" + parsed.Target;
                    Plugin.LogHyper("TRADE-PENDING", "verdict=FAIL reason=" + Plugin.Esc(reason) + " amount=" + amount + " playerBalance=" + playerBalance + " npc=" + npc.agentName + "/" + npc.agentID + " npcInv{" + Plugin.InventoryState(npc) + "}");
                    Plugin.RecordTradeProposal(npc, false, reason);
                    Plugin.LogTask("trade", false, reason);
                    return;
                }
                if (item.invItemName == "Money" || item.invItemName == "Fist" || item.questItem || item.CantDrop(npc))
                {
                    string reason = "item not tradeable item=" + item.invItemName + " questItem=" + item.questItem;
                    Plugin.LogHyper("TRADE-PENDING", "verdict=FAIL reason=" + Plugin.Esc(reason) + " amount=" + amount + " playerBalance=" + playerBalance + " npc=" + npc.agentName + "/" + npc.agentID);
                    Plugin.RecordTradeProposal(npc, false, reason);
                    Plugin.LogTask("trade", false, reason);
                    return;
                }
                discountPercent = Plugin.DiscountPercentFor(npc, "item:" + Plugin.NormalizeDiscountTarget(item.invItemName));
                if (discountPercent > 0)
                {
                    amount = Mathf.Max(1, Mathf.RoundToInt(originalAmount * (100 - discountPercent) / 100f));
                    Plugin.LogHyper("TRADE-DISCOUNT", "item=" + item.invItemName + " originalAmount=" + originalAmount + " discountPercent=" + discountPercent + " finalAmount=" + amount + " npc=" + npc.agentName + "/" + npc.agentID);
                }
                if (playerBalance < amount)
                {
                    string reason = "insufficient funds item=" + item.invItemName + " originalAmount=" + originalAmount + " discountPercent=" + discountPercent + " amount=" + amount + " playerBalance=" + playerBalance;
                    Plugin.LogHyper("TRADE-PENDING", "verdict=FAIL reason=" + Plugin.Esc(reason) + " npc=" + npc.agentName + "/" + npc.agentID + " itemStaysWithSeller=true");
                    Plugin.RecordTradeProposal(npc, false, reason);
                    Plugin.LogTask("trade", false, reason);
                    Plugin.AddTradeHistory(sheet, "[trade failed: player only had $" + playerBalance + ", price was $" + amount + " for " + item.invItemName + ", item not sold]");
                    Plugin.TradeSay(npc, "That is $" + amount + ". You only got $" + playerBalance + ".");
                    return;
                }
                Plugin.PendingTrade existing;
                if (Plugin.PendingTrades.TryGetValue(npc.agentID, out existing) && existing.Npc == npc)
                {
                    Plugin.CancelPendingTrade(existing, "replaced by a new trade proposal", false, "");
                }
                Plugin.PendingTrade trade = new Plugin.PendingTrade();
                trade.TradeId = Plugin.NextTradeId++;
                trade.Npc = npc;
                trade.Sheet = sheet;
                trade.Item = item;
                trade.ItemName = item.invItemName;
                trade.ItemCountSnapshot = item.invItemCount;
                trade.Amount = amount;
                trade.CreatedAt = Time.time;
                Plugin.PendingTrades[npc.agentID] = trade;
                string okReason = "item=" + item.invItemName + " count=" + item.invItemCount + " originalAmount=" + originalAmount + " discountPercent=" + discountPercent + " amount=" + amount + " playerBalance=" + playerBalance + " expiresInSec=60 confirm=interaction menu button";
                Plugin.LogHyper("TRADE-PENDING", "verdict=PENDING " + Plugin.Esc(okReason) + " npc=" + npc.agentName + "/" + npc.agentID + " nothingMoved=true");
                Plugin.RecordTradeProposal(npc, true, okReason);
                Plugin.AddTradeHistory(sheet, "[trade pending: " + item.invItemName + " for $" + amount + ", waiting for player to confirm at interaction menu, nothing sold yet]");
                Plugin.TradeSay(npc, Plugin.TradeItemLabel(item) + " for $" + amount + ". Interact with me to confirm.");
            }
            catch (Exception ex)
            {
                Plugin.LogError("TRADE", ex, "TradeProposal target=" + parsed.Target + " amountRaw=" + parsed.AmountRaw);
                Plugin.RecordTradeProposal(npc, false, "exception " + ex.Message);
                Plugin.LogTask("trade", false, ex.Message);
            }
        }
        private static void GiveItem(Agent npc, Agent player, ParsedReply parsed)
        {
            Plugin.LogHyper("GIVE", "begin target=" + Plugin.Esc(parsed.Target) + " amount=" + parsed.Amount + " npcInv{" + Plugin.InventoryState(npc) + "} playerInv{" + Plugin.InventoryState(player) + "}");
            InvItem item = FindItem(npc, parsed.Target);
            if (item == null)
            {
                Plugin.LogHyper("GIVE", "FAIL item not in npc inventory target=" + Plugin.Esc(parsed.Target));
                Plugin.LogTask("give", false, "item not owned target=" + parsed.Target);
                return;
            }
            int amount = Mathf.Min(parsed.Amount, item.invItemCount);
            Plugin.LogHyper("GIVE", "item=" + item.invItemName + " owned=" + item.invItemCount + " requested=" + parsed.Amount + " giving=" + amount + " partial=" + (amount < parsed.Amount));
            if (Plugin.IsDurabilityItem(item) && item.invItemName != "Money")
            {
                npc.inventory.GiveItem(item, player);
                Plugin.LogHyper("GIVE", "vanilla GiveItem done npcInv{" + Plugin.InventoryState(npc) + "} playerInv{" + Plugin.InventoryState(player) + "}");
                return;
            }
            if (!player.inventory.hasEmptySlotForItem(item))
            {
                Plugin.LogHyper("GIVE", "player inventory full, dropping amount at npc feet");
                npc.inventory.DropItemAmount(item, amount);
                return;
            }
            InvItem added = player.inventory.AddItem(item.invItemName, amount, item.contents, item.chunks, item.sectors, -1, true, false, 0, 0, false, item.itemType, item.isWeapon, item.tiedToItemCode, item.identifiedContents, item.specificChunk, item.specificSector, -1, item.maxAmmo, item.itemValue, false);
            if (added == null)
            {
                Plugin.LogHyper("GIVE", "player AddItem returned null, dropping amount at npc feet");
                npc.inventory.DropItemAmount(item, amount);
                Plugin.LogHyper("GIVE", "drop fallback done npcInv{" + Plugin.InventoryState(npc) + "}");
                return;
            }
            npc.inventory.SubtractFromItemCount(item, amount);
            if (item.invItemName == "Money") { npc.inventory.MoneyCheck(); player.inventory.MoneyCheck(); }
            Plugin.LogHyper("GIVE", "transfer done npcInv{" + Plugin.InventoryState(npc) + "} playerInv{" + Plugin.InventoryState(player) + "}");
        }

        private static void DropItem(Agent npc, ParsedReply parsed)
        {
            Plugin.LogHyper("DROP", "begin target=" + Plugin.Esc(parsed.Target) + " amount=" + parsed.Amount + " npcInv{" + Plugin.InventoryState(npc) + "}");
            string dropWanted = NormalizeTarget(parsed.Target);
            if (dropWanted == "inventory" || dropWanted == "everything" || dropWanted == "allitems" || dropWanted == "all")
            {
                List<InvItem> dropAll = new List<InvItem>(npc.inventory.InvItemList);
                int droppedStacks = 0;
                foreach (InvItem stack in dropAll)
                {
                    if (stack == null || stack.invItemCount <= 0) continue;
                    Plugin.LogHyper("DROP", "drop inventory stack item=" + stack.invItemName + " count=" + stack.invItemCount);
                    npc.inventory.DropItemAmount(stack, stack.invItemCount);
                    droppedStacks++;
                }
                Plugin.LogHyper("DROP", "drop inventory done stacks=" + droppedStacks + " npcInv{" + Plugin.InventoryState(npc) + "}");
                if (droppedStacks == 0) Plugin.LogTask("drop", false, "inventory empty, nothing to drop");
                return;
            }
            InvItem item = FindItem(npc, parsed.Target);
            if (item == null)
            {
                Plugin.LogHyper("DROP", "FAIL item not owned target=" + Plugin.Esc(parsed.Target));
                Plugin.LogTask("drop", false, "item not owned target=" + parsed.Target);
                return;
            }
            int dropAmount = Mathf.Clamp(parsed.Amount, 1, item.invItemCount);
            Plugin.LogHyper("DROP", "dropping item=" + item.invItemName + " owned=" + item.invItemCount + " requested=" + parsed.Amount + " dropping=" + dropAmount);
            npc.inventory.DropItemAmount(item, dropAmount);
            Plugin.LogHyper("DROP", "done npcInv{" + Plugin.InventoryState(npc) + "}");
        }

        private static InvItem FindItem(Agent npc, string target)
        {
            if (npc == null || npc.inventory == null || string.IsNullOrEmpty(target)) return null;
            string wanted = NormalizeTarget(target);
            InvItem prefix = null;
            InvItem substring = null;
            foreach (InvItem item in npc.inventory.InvItemList)
            {
                if (item == null || string.IsNullOrEmpty(item.invItemName) || item.invItemCount <= 0) continue;
                string name = NormalizeTarget(item.invItemName);
                string label = NormalizeTarget(ShortIds.Label(item.invItemName, item.itemNetID));
                string shortLabel = NormalizeTarget(ShortIds.ShortLabel(item.invItemName, item.itemNetID));
                if (name == wanted || (label == wanted || shortLabel == wanted)) return item;
                if (prefix == null && (name.StartsWith(wanted) || wanted.StartsWith(name))) prefix = item;
                if (substring == null && (name.Contains(wanted) || wanted.Contains(name))) substring = item;
            }
            return prefix ?? substring;
        }

        private static PlayfieldObject ResolveHackTarget(Agent npc, string target)
        {
            if (IsNoneTarget(target)) return null;
            string wanted = NormalizeTarget(target);
            PlayfieldObject best = null;
            float bestDist = float.MaxValue;
            int rejected = 0;
            foreach (ObjectReal obj in GameController.gameController.objectRealList)
            {
                if (obj == null || obj.destroyed) continue;
                string label = NormalizeTarget(ShortIds.Label(obj.objectName, obj.GetInstanceID()));
                string shortLabel = NormalizeTarget(ShortIds.ShortLabel(obj.objectName, obj.GetInstanceID()));
                string name = NormalizeTarget(obj.objectName);
                bool hackWantedHasDigit = false;
                foreach (char wc in wanted) if (char.IsDigit(wc)) hackWantedHasDigit = true;
                bool match = (label == wanted || shortLabel == wanted) || name == wanted || (!hackWantedHasDigit && wanted.Contains("computer") && name.Contains("computer"));
                if (!match) continue;
                float dist = Vector2.Distance(npc.tr.position, obj.tr.position);
                if (!obj.hackable || !obj.functional || obj.hiredHackerHacking || dist > 25f) { rejected++; continue; }
                if (dist < bestDist) { bestDist = dist; best = obj; }
            }
            if (best != null)
            {
                Plugin.LogHyper("TARGET-HACK", "target=" + Plugin.Esc(target) + " resolved object=" + best.objectName + " dist=" + Plugin.F(bestDist) + " rejectedNonHackableOrFar=" + rejected);
                return best;
            }
            Agent agentTarget = ResolveAgent(target);
            if (agentTarget != null)
            {
                float agentDist = Vector2.Distance(npc.tr.position, agentTarget.tr.position);
                bool agentHackable = (agentTarget.hackable && agentTarget.isPlayer == 0) || agentTarget.slaveOwners.Count > 0;
                if (!agentHackable || agentTarget.dead || agentTarget.hiredHackerHacking || agentDist > 25f)
                {
                    Plugin.LogHyper("TARGET-HACK", "target=" + Plugin.Esc(target) + " agent rejected hackable=" + agentHackable + " dead=" + agentTarget.dead + " alreadyHacked=" + agentTarget.hiredHackerHacking + " dist=" + Plugin.F(agentDist));
                    return null;
                }
                Plugin.LogHyper("TARGET-HACK", "target=" + Plugin.Esc(target) + " resolved agent=" + agentTarget.agentName + "/" + agentTarget.agentID + " dist=" + Plugin.F(agentDist));
            }
            return agentTarget;
        }

        private static Agent ResolveAgent(string target)
        {
            if (IsNoneTarget(target))
            {
                return null;
            }
            string wanted = NormalizeTarget(target);
            Agent best = null;
            float bestDist = float.MaxValue;
            Agent player = GameController.gameController.playerAgent;
            if (wanted == "player")
            {
                Plugin.LogHyper("TARGET-AGENT", "target=" + Plugin.Esc(target) + " resolved Player");
                return player;
            }
            List<string> candidates = new List<string>();
            int scanned = 0;
            foreach (Agent other in GameController.gameController.agentList)
            {
                scanned++;
                if (other == null || other.dead) continue;
                string label = NormalizeTarget(other.agentName + " (" + other.agentRealName + ") #" + ShortIds.For(other.agentName, other.agentID));
                string shortLabel = NormalizeTarget(other.agentName + " #" + ShortIds.For(other.agentName, other.agentID));
                string realName = NormalizeTarget(other.agentRealName);
                bool wantedHasDigit = false;
                foreach (char wc in wanted) if (char.IsDigit(wc)) wantedHasDigit = true;
                bool agentMatch = wantedHasDigit ? ((label == wanted || shortLabel == wanted)) : ((label == wanted || shortLabel == wanted) || label.Contains(wanted) || (realName.Length > 0 && wanted.Contains(realName)));
                if (agentMatch)
                {
                    float dist = player != null ? Vector2.Distance(player.tr.position, other.tr.position) : 0f;
                    candidates.Add(other.agentName + " (" + Plugin.Esc(other.agentRealName) + ") id=" + other.agentID + " distToPlayer=" + Plugin.F(dist) + " labelNorm=" + label);
                    if (dist < bestDist)
                    {
                        bestDist = dist;
                        best = other;
                    }
                }
            }
            Plugin.LogHyper("TARGET-AGENT", "target=" + Plugin.Esc(target) + " wantedNorm=" + wanted + " scanned=" + scanned + " matches=" + candidates.Count + " [" + string.Join(" | ", candidates.ToArray()) + "] chosen=" + Plugin.AgentState(best));
            return best;
        }

        private static void Unlock(Agent npc, ParsedReply parsed, bool lockpick = false)
        {
            if (IsNoneTarget(parsed.Target))
            {
                Plugin.TerminalUnlockFailures[npc.agentID] = "no target";
                Plugin.LogTask("unlock", false, "no target, refusing nearest-door wildcard");
                return;
            }
            string wanted = NormalizeTarget(parsed.Target);
            ObjectReal best = null;
            List<string> doorCandidates = new List<string>();
            foreach (ObjectReal obj in GameController.gameController.objectRealList)
            {
                if (obj == null || (obj.objectName != "Door" && obj.objectName != "Safe")) continue;
                float doorDist = Vector2.Distance(npc.tr.position, obj.tr.position);
                if (doorDist <= 30f) doorCandidates.Add(Plugin.ObjectState(obj) + " dist=" + Plugin.F(doorDist));
                string label = NormalizeTarget(ShortIds.Label(obj.objectName, obj.GetInstanceID()));
                string shortLabel = NormalizeTarget(ShortIds.ShortLabel(obj.objectName, obj.GetInstanceID()));
                string oldLabel = NormalizeTarget(obj.objectName + " (" + obj.GetInstanceID() + ")");
                if ((label == wanted || shortLabel == wanted) || oldLabel == wanted || wanted == NormalizeTarget(obj.GetInstanceID().ToString()))
                {
                    best = obj;
                    break;
                }
            }
            Plugin.LogHyper("TARGET-UNLOCK", "target=" + Plugin.Esc(parsed.Target) + " wantedNorm=" + wanted + " exactDoor=" + Plugin.ObjectState(best) + " doorsWithin30m=" + doorCandidates.Count + " [" + string.Join(" | ", doorCandidates.ToArray()) + "]");
            bool unlockWantedHasDigit = false;
            foreach (char wc in wanted) if (char.IsDigit(wc)) unlockWantedHasDigit = true;
            if (best == null && !unlockWantedHasDigit && (wanted.StartsWith("door") || wanted.StartsWith("safe")))
            {
                string wantedType = wanted.StartsWith("door") ? "door" : "safe";
                float bestDist = 999f;
                foreach (ObjectReal obj in GameController.gameController.objectRealList)
                {
                    if (obj == null || NormalizeTarget(obj.objectName) != wantedType) continue;
                    Door d = obj as Door;
                    Safe sf = obj as Safe;
                    if ((d == null || !d.locked) && (sf == null || !sf.locked)) continue;
                    float dist = Vector2.Distance(npc.tr.position, obj.tr.position);
                    if (dist < bestDist) { best = obj; bestDist = dist; }
                }
            }
            if (best == null)
            {
                Plugin.TerminalUnlockFailures[npc.agentID] = "no locked door/safe resolved target=" + parsed.Target;
                Plugin.LogTask("unlock", false, "no locked door resolved for target=" + parsed.Target);
                Plugin.LogNearbySnapshot("UNLOCK-UNRESOLVED-NEARBY", npc);
                return;
            }
            Plugin.LogHyper("TARGET-UNLOCK", "chosen=" + Plugin.ObjectState(best) + " closestFallback=" + (wanted.StartsWith("door") || wanted.StartsWith("safe")) + " lockpick=" + lockpick);
            Door chosenDoor = best as Door;
            Safe chosenSafe = best as Safe;
            if ((chosenDoor != null && !chosenDoor.locked) || (chosenSafe != null && !chosenSafe.locked))
            {
                Plugin.TerminalUnlockFailures[npc.agentID] = "already unlocked";
                Plugin.LogTask("unlock", false, "already unlocked target=" + ShortIds.Label(best.objectName, best.GetInstanceID()));
                return;
            }
            npc.agentActive = true;
            npc.assignedObject = best;
            if (lockpick && best is Door) npc.agentInteractions.LockpickDoor(npc, GameController.gameController.playerAgent, best);
            else npc.agentInteractions.GoHere(npc, GameController.gameController.playerAgent, best.tr.position);
            Plugin.LogHyper("TARGET-UNLOCK", (lockpick ? "LockpickDoor called" : "GoHere unlock") + " job=" + npc.job + " assignedObject=" + Plugin.ObjectState(npc.assignedObject) + " npc=" + Plugin.AgentState(npc));
            Plugin.Instance.StartCoroutine(StealHelper.LootWhenArrived(npc, best, true, lockpick));
        }

        private static void Steal(Agent npc, ParsedReply parsed)
        {
            if (IsNoneTarget(parsed.Target))
            {
                Plugin.LogTask("steal", false, "no target, refusing nearest-container wildcard");
                return;
            }
            ObjectReal best = null;
            float bestDist = float.MaxValue;
            string wanted = NormalizeTarget(parsed.Target);
            if (wanted.Contains("garbagecan")) wanted = wanted.Replace("garbagecan", "trashcan");
            if (wanted.Contains("refrigerator")) wanted = wanted.Replace("refrigerator", "fridge");
            List<string> stealCandidates = new List<string>();
            int stealScanned = 0;
            foreach (ObjectReal obj in GameController.gameController.objectRealList)
            {
                stealScanned++;
                if (obj == null) continue;
                string name = obj.objectName;
                if (name != "Chest" && name != "ChestBasic" && name != "Safe" && name != "Fridge" && name != "Refrigerator" && name != "TrashCan" && name != "Crate" && name != "Locker" && name != "Desk" && name != "Shelf") continue;
                string label = NormalizeTarget(ShortIds.Label(name, obj.GetInstanceID()));
                string shortLabel = NormalizeTarget(ShortIds.ShortLabel(name, obj.GetInstanceID()));
                string oldLabel = NormalizeTarget(name + " (" + obj.GetInstanceID() + ")");
                string containerName = NormalizeTarget(name).Replace("refrigerator", "fridge");
                bool wantedHasId = false;
                foreach (char wc in wanted) if (char.IsDigit(wc)) wantedHasId = true;
                bool match = wantedHasId ? ((label == wanted || shortLabel == wanted) || oldLabel == wanted) : ((label == wanted || shortLabel == wanted) || label.Contains(wanted) || wanted.Contains(containerName) || containerName.Contains(wanted));
                float dist = Vector2.Distance(npc.tr.position, obj.tr.position);
                stealCandidates.Add(Plugin.ObjectState(obj) + " dist=" + Plugin.F(dist) + " match=" + match);
                if (!match) continue;
                if (dist < bestDist)
                {
                    bestDist = dist;
                    best = obj;
                }
            }
            Plugin.LogHyper("TARGET-STEAL", "target=" + Plugin.Esc(parsed.Target) + " wantedNorm=" + wanted + " scanned=" + stealScanned + " containers=[" + string.Join(" | ", stealCandidates.ToArray()) + "] chosen=" + Plugin.ObjectState(best) + " chosenDist=" + Plugin.F(bestDist));
            if (best == null)
            {
                Plugin.LogTask("steal", false, "container unresolved target=" + parsed.Target);
                Plugin.LogNearbySnapshot("STEAL-UNRESOLVED-NEARBY", npc);
                return;
            }
            npc.agentActive = true;
            npc.agentInteractions.GoHere(npc, GameController.gameController.playerAgent, best.tr.position);
            npc.assignedObject = best;
            Plugin.LogHyper("TARGET-STEAL", "GoHere called job=" + npc.job + " assignedObject=" + Plugin.ObjectState(npc.assignedObject) + " npc=" + Plugin.AgentState(npc));
            Plugin.Instance.StartCoroutine(StealHelper.LootWhenArrived(npc, best));
        }
    }

    public static class StealHelper
    {
        public static IEnumerator LootWhenArrived(Agent npc, ObjectReal target, bool unlockOnly = false, bool lockpick = false)
        {
            int gen = Plugin.QueueGenerations.ContainsKey(npc.agentID) ? Plugin.QueueGenerations[npc.agentID] : 0;
            Plugin.LogHyper("LOOT", "LootWhenArrived begin target=" + Plugin.ObjectState(target) + " npc=" + Plugin.AgentState(npc));
            float waited = 0f;
            Vector3 lastPos = npc.tr.position;
            float stuckTime = 0f;
            while (waited < 25f)
            {
                if (gen != 0 && (!Plugin.QueueGenerations.ContainsKey(npc.agentID) || Plugin.QueueGenerations[npc.agentID] != gen)) yield break;
                if (target == null || target.destroyed) { Plugin.LogHyper("TARGET", "target broken/destroyed, call invalid, aborting"); yield break; }
                if (npc == null || npc.dead || target == null)
                {
                    Plugin.LogHyper("LOOT", "abort waited=" + Plugin.F(waited) + " npcNull=" + (npc == null) + " npcDead=" + (npc != null && npc.dead) + " targetNull=" + (target == null));
                    yield break;
                }
                float lootDist = Vector2.Distance(npc.tr.position, target.tr.position);
                float assignedDist = Vector2.Distance(npc.tr.position, npc.assignedPos);
                if (Plugin.VerboseEnabled()) Plugin.LogHyper("LOOT-POLL", "waited=" + Plugin.F(waited) + "/25 dist=" + Plugin.F(lootDist) + " job=" + Plugin.Esc(npc.job) + " pos=" + npc.tr.position + " target=" + Plugin.ObjectState(target) + " goals{" + Plugin.GoalsState(npc) + "}");
                if (lootDist < 1.4f || (assignedDist < 0.8f && lootDist < 2.2f))
                {
                    try
                    {
                        Door door = target as Door;
                        if (door != null && door.locked && lockpick)
                        {
                            Plugin.LogHyper("LOOT", "lockpicking door, waiting for vanilla lockpick job");
                            yield break;
                        }
                        if (door != null && door.locked)
                        {
                            InvItem key = null;
                            foreach (InvItem inv in npc.inventory.InvItemList)
                            {
                                if ((inv.invItemName == "Key" || inv.invItemName == "KeyCard") && inv.invItemCount > 0 && (inv.chunks.Contains(door.startingChunk) || (door.startingSector != 0 && inv.sectors.Contains(door.startingSector)))) { key = inv; break; }
                            }
                            if (key == null)
                            {
                                Plugin.TerminalUnlockFailures[npc.agentID] = "no matching key chunk=" + door.startingChunk + " sector=" + door.startingSector;
                                Plugin.LogTask("unlock", false, "npc has no matching key for Door (" + door.GetInstanceID() + ") chunk=" + door.startingChunk + " sector=" + door.startingSector + " npcInv{" + Plugin.InventoryState(npc) + "}");
                                yield break;
                            }
                            npc.inventory.SubtractFromItemCount(key, 1);
                            door.Unlock();
                            door.noEntryCleared = true;
                            door.canComeIn = true;
                            door.OpenDoor(npc);
                            Plugin.LogHyper("LOOT", "door unlocked with " + key.invItemName + " lockedAfter=" + door.locked);
                        }
                        Safe safe = target as Safe;
                        if (safe != null && safe.locked && unlockOnly)
                        {
                            InvItem combo = null;
                            foreach (InvItem inv in npc.inventory.InvItemList)
                            {
                                if (inv.invItemName == "SafeCombination" && inv.invItemCount > 0 && inv.specificChunk == safe.startingChunk) { combo = inv; break; }
                            }
                            if (combo == null)
                            {
                                Plugin.TerminalUnlockFailures[npc.agentID] = "no matching SafeCombination chunk=" + safe.startingChunk;
                                Plugin.LogTask("unlock", false, "npc has no matching SafeCombination for Safe (" + safe.GetInstanceID() + ") chunk=" + safe.startingChunk + " npcInv{" + Plugin.InventoryState(npc) + "}");
                                yield break;
                            }
                            npc.inventory.SubtractFromItemCount(combo, 1);
                            safe.locked = false;
                            safe.hackable = false;
                            Plugin.LogHyper("LOOT", "safe unlocked with SafeCombination lockedAfter=" + safe.locked);
                        }
                        else if (safe != null && safe.locked)
                        {
                            Plugin.TerminalUnlockFailures[npc.agentID] = "safe locked, unlock first";
                            Plugin.LogTask("steal", false, "Safe is locked, unlock first target=" + target.objectName + " (" + target.GetInstanceID() + ")");
                            yield break;
                        }
                        bool transferred = unlockOnly;
                        if (!unlockOnly && door == null && target.objectInvDatabase != null && target.objectInvDatabase.InvItemList != null)
                        {
                            List<InvItem> lootCopy = new List<InvItem>(target.objectInvDatabase.InvItemList);
                            foreach (InvItem lootItem in lootCopy)
                            {
                                if (lootItem == null || lootItem.invItemCount <= 0) continue;
                                int lootCount = lootItem.invItemCount;
                                if (!npc.inventory.hasEmptySlotForItem(lootItem))
                                {
                                    Plugin.LogHyper("LOOT", "npc inventory full, leaving " + lootItem.invItemName + " x" + lootCount + " in " + target.objectName);
                                    continue;
                                }
                                InvItem lootAdded = npc.inventory.AddItem(lootItem.invItemName, lootCount, lootItem.contents, lootItem.chunks, lootItem.sectors, -1, true, false, 0, 0, false, lootItem.itemType, lootItem.isWeapon, lootItem.tiedToItemCode, lootItem.identifiedContents, lootItem.specificChunk, lootItem.specificSector, -1, lootItem.maxAmmo, lootItem.itemValue, false);
                                if (lootAdded == null)
                                {
                                    Plugin.LogHyper("LOOT", "AddItem returned null, leaving " + lootItem.invItemName + " x" + lootCount + " in " + target.objectName + " (" + target.GetInstanceID() + ")");
                                    continue;
                                }
                                target.objectInvDatabase.SubtractFromItemCount(lootItem, lootCount);
                                transferred = true;
                                Plugin.LogHyper("LOOT", "transferred " + lootItem.invItemName + " x" + lootCount + " from " + target.objectName + " (" + target.GetInstanceID() + ")");
                            }
                        }
                        if (!transferred)
                        {
                            Plugin.LogHyper("LOOT", "Interact begin npcInvBefore{" + Plugin.InventoryState(npc) + "}");
                            target.Interact(npc);
                        }
                        Plugin.LogHyper("LOOT", "loot done transferred=" + transferred + " waited=" + Plugin.F(waited) + " npcInvAfter{" + Plugin.InventoryState(npc) + "} npc=" + Plugin.AgentState(npc));
                    }
                    catch (Exception ex)
                    {
                        Plugin.Instance.LogWarning("Container loot failed: " + ex.Message);
                        Plugin.LogError("LOOT", ex, "Interact target=" + Plugin.ObjectState(target));
                    }
                    yield break;
                }
                if (Vector2.Distance(npc.tr.position, lastPos) < 0.05f) stuckTime += 0.5f;
                else { stuckTime = 0f; lastPos = npc.tr.position; }
                if (stuckTime >= 3f)
                {
                    stuckTime = 0f;
                    npc.agentActive = true;
                    npc.tempDontMove = false;
                    if (lockpick && target is Door) npc.agentInteractions.LockpickDoor(npc, GameController.gameController.playerAgent, target);
                    else npc.agentInteractions.GoHere(npc, GameController.gameController.playerAgent, target.tr.position);
                    Plugin.LogHyper("LOOT", "stuck, path re-issued dist=" + Plugin.F(lootDist) + " target=" + Plugin.ObjectState(target) + " job=" + npc.job);
                }
                waited += 0.5f;
                yield return new WaitForSeconds(0.5f);
            }
            Plugin.LogHyper("LOOT", "TIMEOUT 25s target=" + Plugin.ObjectState(target) + " npc=" + Plugin.AgentState(npc));
            Plugin.LogNearbySnapshot("LOOT-TIMEOUT-NEARBY", npc);
        }

        public static IEnumerator InteractWhenArrived(Agent npc, ObjectReal target)
        {
            int gen = Plugin.QueueGenerations.ContainsKey(npc.agentID) ? Plugin.QueueGenerations[npc.agentID] : 0;
            Plugin.LogHyper("INTERACT", "begin target=" + Plugin.ObjectState(target) + " npc=" + Plugin.AgentState(npc));
            float waited = 0f;
            Vector3 lastPos = npc.tr.position;
            float stuckTime = 0f;
            while (waited < 25f)
            {
                if (gen != 0 && (!Plugin.QueueGenerations.ContainsKey(npc.agentID) || Plugin.QueueGenerations[npc.agentID] != gen)) yield break;
                if (target == null || target.destroyed) { Plugin.LogHyper("TARGET", "target broken/destroyed, call invalid, aborting"); yield break; }
                if (npc == null || npc.dead || target == null) yield break;
                float dist = Vector2.Distance(npc.tr.position, target.tr.position);
                if (dist < 1.4f)
                {
                    try
                    {
                        SwitchBasic switchBasic = target as SwitchBasic;
                        AlarmButton alarmButton = target as AlarmButton;
                        Door interactDoor = target as Door;
                        if (switchBasic != null) switchBasic.ToggleSwitch();
                        else if (alarmButton != null) alarmButton.ToggleSwitch(npc, null);
                        else if (interactDoor != null && !interactDoor.locked) interactDoor.OpenDoor(npc);
                        else target.Interact(npc);
                        if (npc.interactingAgent != null && npc.interactingAgent == GameController.gameController.playerAgent) npc.StopInteraction();
                        Plugin.LogHyper("INTERACT", "done target=" + Plugin.ObjectState(target) + " waited=" + Plugin.F(waited));
                    }
                    catch (Exception ex) { Plugin.LogError("INTERACT", ex, "Interact target=" + Plugin.ObjectState(target)); }
                    yield break;
                }
                if (Vector2.Distance(npc.tr.position, lastPos) < 0.05f) stuckTime += 0.5f;
                else { stuckTime = 0f; lastPos = npc.tr.position; }
                if (stuckTime >= 3f)
                {
                    stuckTime = 0f;
                    npc.agentActive = true;
                    npc.agentInteractions.GoHere(npc, GameController.gameController.playerAgent, target.tr.position);
                    Plugin.LogHyper("INTERACT", "stuck, GoHere re-issued dist=" + Plugin.F(dist) + " target=" + Plugin.ObjectState(target));
                }
                waited += 0.5f;
                yield return new WaitForSeconds(0.5f);
            }
            Plugin.LogHyper("INTERACT", "TIMEOUT target=" + Plugin.ObjectState(target));
        }
    }

    public static class OllamaClient
    {
        public static string Chat(string baseUrl, string model, string prompt)
        {
            string url = baseUrl.TrimEnd('/') + "/api/chat";
            string body = "{\"model\":\"" + JsonEscape(model) + "\",\"think\":false,\"stream\":false," +
                "\"options\":{\"num_predict\":200,\"temperature\":0.8,\"repeat_penalty\":1.1}," +
                "\"messages\":[{\"role\":\"user\",\"content\":\"" + JsonEscape(prompt) + "\"}]}";
            Plugin.LogHyper("OLLAMA-CLIENT", "Chat url=" + url + " model=" + model + " promptChars=" + prompt.Length + " bodyChars=" + body.Length);
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = "POST";
            request.ContentType = "application/json";
            request.Timeout = 120000;
            byte[] bytes = Encoding.UTF8.GetBytes(body);
            request.ContentLength = bytes.Length;
            using (Stream stream = request.GetRequestStream())
            {
                stream.Write(bytes, 0, bytes.Length);
            }
            using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
            using (StreamReader reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
            {
                string json = reader.ReadToEnd();
                Plugin.LogHyper("OLLAMA-CLIENT", "response status=" + response.StatusCode + " jsonChars=" + json.Length);
                Plugin.LogHyperBlock("OLLAMA-RESPONSE", "full ollama json", json);
                string extracted = ExtractContent(json);
                Plugin.LogHyper("OLLAMA-CLIENT", "extracted null=" + (extracted == null) + " chars=" + (extracted != null ? extracted.Length : 0));
                return extracted;
            }
        }


        public static string ExtractContent(string json)
        {
            if (json == null)
            {
                Plugin.LogHyper("EXTRACT", "FAIL json null");
                return null;
            }
            string marker = "\"content\"";
            int start = json.IndexOf(marker, StringComparison.Ordinal);
            if (start >= 0)
            {
                int colon = json.IndexOf(':', start + marker.Length);
                int valueStart = colon >= 0 ? colon + 1 : -1;
                while (valueStart >= 0 && valueStart < json.Length && char.IsWhiteSpace(json[valueStart])) valueStart++;
                if (valueStart < 0 || valueStart >= json.Length || json[valueStart] != '"')
                {
                    Plugin.LogHyper("EXTRACT", "FAIL content value is not a string");
                    return null;
                }
                int quote = valueStart;
                start = quote >= 0 ? quote - marker.Length : -1;
                marker = "\"content\":\"";
                if (start >= 0 && json.Substring(quote, 1) == "\"") start = quote - (marker.Length - 1);
            }
            Plugin.LogHyper("EXTRACT", "jsonChars=" + json.Length + " contentMarkerIndex=" + start);
            if (start < 0)
            {
                Plugin.LogHyperBlock("EXTRACT-FAIL-JSON", "json with no content marker", json);
                return null;
            }
            start += marker.Length;
            StringBuilder sb = new StringBuilder();
            for (int i = start; i < json.Length; i++)
            {
                char c = json[i];
                if (c == '\\' && i + 1 < json.Length)
                {
                    char next = json[++i];
                    if (next == 'n') sb.Append('\n');
                    else if (next == 't') sb.Append('\t');
                    else if (next == 'r') sb.Append('\r');
                    else if (next == 'u' && i + 4 < json.Length)
                    {
                        string hex = json.Substring(i + 1, 4);
                        int code;
                        if (int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out code))
                        {
                            sb.Append((char)code);
                            i += 4;
                        }
                    }
                    else sb.Append(next);
                }
                else if (c == '"')
                {
                    break;
                }
                else
                {
                    sb.Append(c);
                }
            }
            string extracted = sb.ToString();
            Plugin.LogHyper("EXTRACT", "extracted chars=" + extracted.Length);
            Plugin.LogHyperBlock("EXTRACTED", "extracted content", extracted);
            return extracted;
        }

        public static string JsonEscape(string text)
        {
            StringBuilder sb = new StringBuilder();
            foreach (char c in text)
            {
                if (c == '"') sb.Append("\\\"");
                else if (c == '\\') sb.Append("\\\\");
                else if (c == '\n') sb.Append("\\n");
                else if (c == '\r') sb.Append("\\r");
                else if (c == '\t') sb.Append("\\t");
                else if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                else sb.Append(c);
            }
            return sb.ToString();
        }
    }
}
