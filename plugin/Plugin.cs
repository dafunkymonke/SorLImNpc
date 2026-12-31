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
    public class npc1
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
    public class modmain : BaseUnityPlugin
    {
        public static modmain Instance;
        public static ConfigEntry<string> ollamaurl;
        public static ConfigEntry<string> Provider;
        public static ConfigEntry<string> openrkey;
        public static ConfigEntry<string> openrmod;
        public static ConfigEntry<string> modname;
        public static ConfigEntry<string> plrgender;
        public static ConfigEntry<bool> dbgmenu;
        public static ConfigEntry<bool> verblog;
        public static ConfigEntry<bool> dropqol;
        public static ConfigEntry<bool> autodbg;
        public static ConfigEntry<bool> nowithdr;
        public static ConfigEntry<bool> dumpdlg;
        private bool did_dump;
        private float nextwdchk;
        private bool qlreq;
        private bool qlarg;
        private int qlstage;
        private float nextqtick;
        private float qlsince;
        private float qlready;
        private float nextqlog;

        public static readonly Dictionary<int, npc1> Sheets = new Dictionary<int, npc1>();
        public static readonly System.Random rng1 = new System.Random();

        public Agent chatnpc;
        public npc1 chatsheet1;
        public string inptext = "";
        public bool iswait;
        public string statline = "";
        public string sesgender = "";
        public float plrhp0;
        public string lastprmt = "";
        public string lastraw1 = "";
        public bool showdbg;
        public bool showlog1;
        public static bool rcvon;
        public static int rcvid = -1;
        public static int rcvamt = 0;
        public static readonly Dictionary<string, int> Discounts = new Dictionary<string, int>();
        public static readonly Dictionary<string, int> DiscountSetCounts = new Dictionary<string, int>();
        public static readonly Dictionary<string, string> DiscountLabels = new Dictionary<string, string>();
        public static readonly Dictionary<string, int> PriceOverrides = new Dictionary<string, int>();
        public static readonly Dictionary<int, int> PriceOverrideSetCounts = new Dictionary<int, int>();
        public static readonly Dictionary<int, string> PriceOverrideSellers = new Dictionary<int, string>();
        public static readonly Dictionary<int, string> DiscountSellers = new Dictionary<int, string>();
        public class hackbck
        {
            public Agent Agent;
            public Agent PrevEmployer;
            public Agent PrevCommander;
            public PlayfieldObject Target;
            public float StartedAt;
            public int Generation;
            public bool WasFollowing;
        }
        public static readonly Dictionary<int, hackbck> ActiveHacks = new Dictionary<int, hackbck>();
        public static void hackreg(Agent agent, Agent prevEmployer, Agent prevCommander, PlayfieldObject target, int generation = 0)
        {
            if (agent == null) return;
            hackbck existing;
            if (ActiveHacks.TryGetValue(agent.agentID, out existing) && existing.Agent == agent)
            {
                existing.Target = target; existing.StartedAt = Time.time; existing.Generation = generation;
                Agent rePlayer = GameController.gameController != null ? GameController.gameController.playerAgent : null;
                bool ok1 = rePlayer != null && agent.job == "Follow" && prevEmployer == rePlayer;
                if (ok1 || prevEmployer != existing.PrevEmployer) { existing.PrevEmployer = prevEmployer; existing.PrevCommander = prevCommander; existing.WasFollowing = ok1; }
                logh("HACK", "re-registered active hack npc=" + agent.agentName + "/" + agent.agentID + " wasFollowing=" + existing.WasFollowing);
                return;
            }
            Agent hackPlayer = GameController.gameController != null ? GameController.gameController.playerAgent : null;
            ActiveHacks[agent.agentID] = new hackbck { Agent = agent, PrevEmployer = prevEmployer, PrevCommander = prevCommander, Target = target, StartedAt = Time.time, Generation = generation, WasFollowing = hackPlayer != null && agent.job == "Follow" && prevEmployer == hackPlayer };
            logh("HACK", "registered active hack npc=" + agent.agentName + "/" + agent.agentID + " prevEmployer=" + (prevEmployer != null ? prevEmployer.agentName : "none") + " prevCommander=" + (prevCommander != null ? prevCommander.agentName : "none"));
        }
        public static void hackunreg(hackbck state, string reason)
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
                    logh("HACK", "restore skipped, agent unavailable npc=" + agent.agentName + "/" + agent.agentID + " dead=" + agent.dead + " zombified=" + agent.zombified + " prisoner=" + agent.prisoner + " disappeared=" + agent.disappeared + " reason=" + reason);
                    return;
                }
                if (agent.job == "Follow" && agent.employer == player && reason != "floor change")
                {
                    logh("HACK", "active hack superseded by follow/hire, keeping employer npc=" + agent.agentName + "/" + agent.agentID + " reason=" + reason);
                    return;
                }
                if (state.WasFollowing && reason != "floor change") {
                    agent.employer = player;
                    agent.commander = player;
                    agent.job = "Follow";
                    agent.jobCode = jobType.Follow;
                    agent.SetFollowing(player);
                    logh("HACK", "follow restored after hack npc=" + agent.agentName + "/" + agent.agentID + " reason=" + reason);
                    return;
                }
                if (agent.employer == player && state.PrevEmployer != player) agent.employer = state.PrevEmployer;
                if (agent.commander == player && state.PrevCommander != player) agent.commander = state.PrevCommander;
                if(agent.job == "HackSomething") { agent.job = ""; agent.jobCode = jobType.None; }
                bool ok1 = agent.defaultGoal == "Guard" || agent.defaultGoal == "Patrol" || agent.patrolNum > 0;
                if (reason == "floor change" || reason == "superseded" || ok1)
                {
                    logh("HACK", "re-anchor skipped npc=" + agent.agentName + "/" + agent.agentID + " job=" + agent.job + " reason=" + reason);
                    return;
                }
                agent.startingPosition = agent.tr.position;
                agent.originalLocation = agent.tr.position;
                agent.assignedPos = agent.tr.position;
                agent.startingAngle = (int)agent.tr.eulerAngles.z;
                agent.runBackToPosition = false;
                agent.goBackToPosition = false;
                logh("HACK", "re-anchored at hack site npc=" + agent.agentName + "/" + agent.agentID + " pos=" + agent.tr.position + " reason=" + reason);
                logh("HACK", "employer/commander restored npc=" + agent.agentName + "/" + agent.agentID + " reason=" + reason + " prevEmployer=" + (state.PrevEmployer != null ? state.PrevEmployer.agentName : "none") + " prevCommander=" + (state.PrevCommander != null ? state.PrevCommander.agentName : "none") + " targetHiredHackerHacking=" + (state.Target != null && state.Target.hiredHackerHacking));
            }
            catch (Exception ex) { LogError("HACK", ex, "RestoreActiveHack " + reason); }
        }

        public class tradebox
        {
            public Agent Npc;
            public npc1 npc1;
            public InvItem Item;
            public string ItemName = "";
            public int Amount;
            public int ItemCountSnapshot;
            public float CreatedAt;
            public int TradeId;
        }
        public static int nexttrd = 1;
        public static readonly Dictionary<int, int> DisplayedTradeIds = new Dictionary<int, int>();
        public static readonly Dictionary<int, tradebox> PendingTrades = new Dictionary<int, tradebox>();
        public static readonly Dictionary<int, int> TradeProposalCounts = new Dictionary<int, int>();
        public static readonly Dictionary<int, bool> TradeProposalOk = new Dictionary<int, bool>();
        public static readonly Dictionary<int, string> TradeProposalResults = new Dictionary<int, string>();
        private float nexttrdchk;
        public static int moneyall(Agent agent)
        {
            int n = 0;
            try
            {
                if (agent != null && agent.inventory != null)
                {
                    foreach (InvItem item in agent.inventory.InvItemList)
                    {
                        if (item != null && item.invItemName == "Money" && item.invItemCount > 0) n += item.invItemCount;
                    }
                }
            }
            catch (Exception ex) { LogError("TRADE", ex, "TotalMoney"); }
            var tmp1 = n;
            return tmp1;
        }
        public static void savetrade(Agent npc, bool ok, string reason)
        {
            if (npc == null) return;
            TradeProposalCounts[npc.agentID] = (TradeProposalCounts.ContainsKey(npc.agentID) ? TradeProposalCounts[npc.agentID] : 0) + 1;
            TradeProposalOk[npc.agentID] = ok;
            TradeProposalResults[npc.agentID] = reason;
        }
        public static void trdhist(npc1 sheet, string line)
        {
            try
            {
                if (sheet == null) return;
                sheet.History.Add(line);
                trimhist(sheet);
                savenpcs();
            }
            catch (Exception ex) { LogError("TRADE", ex, "AddTradeHistory"); }
        }
        public static void trdsay(Agent npc, string line)
        {
            try { if (npc != null && !npc.dead) npc.Say(line); }
            catch (Exception ex) { LogError("TRADE", ex, "TradeSay"); }
        }
        public static string trdlbl(InvItem item)
        {
            if (item == null) return "item";
            if(item.itemType == "WeaponProjectile") return item.invItemName + " (" + item.invItemCount + " ammo)";
            return durachk(item) || item.invItemCount <= 1 ? item.invItemName : item.invItemName + " x" + item.invItemCount;
        }
        public static void tradecancel(tradebox trade, string reason, bool notice, string sayLine)
        {
            if (trade == null || trade.Npc == null) return;
            tradebox current;
            if (PendingTrades.TryGetValue(trade.Npc.agentID, out current) && current == trade) { PendingTrades.Remove(trade.Npc.agentID); DisplayedTradeIds.Remove(trade.Npc.agentID); }
            logh("TRADE-CANCELLED", "item=" + Esc(trade.ItemName) + " amount=" + trade.Amount + " reason=" + Esc(reason) + " npc=" + trade.Npc.agentName + "/" + trade.Npc.agentID + " ageSec=" + F(Time.time - trade.CreatedAt));
            trdhist(trade.npc1, "[trade cancelled: " + trade.ItemName + " for $" + trade.Amount + ", " + reason + ", nothing sold]");
            if(notice && !string.IsNullOrEmpty(sayLine)) trdsay(trade.Npc, sayLine);
        }
        public static bool stillhaveit(tradebox trade)
        {
            try
            {
                if (trade == null || trade.Npc == null || trade.Npc.inventory == null || trade.Item == null) return false;
                if (trade.Item.invItemCount <= 0 || trade.Item.invItemName != trade.ItemName) return false;
                if (trade.ItemCountSnapshot > 0 && trade.Item.invItemCount != trade.ItemCountSnapshot) return false;
                foreach (InvItem item in trade.Npc.inventory.InvItemList) if (item == trade.Item) return true;
                bool tmp2 = false;
                return tmp2;
            }
            catch (Exception ex) { LogError("TRADE", ex, "TradeItemStillOwned"); return false; }
        }
        public static bool isangry(Agent npc, Agent player)
        {
            try
            {
                if (npc == null || player == null) return false;
                if (npc.opponent == player) return true;
                return npc.relationships != null && npc.relationships.GetRel(player) == "Hateful";
            }
            catch (Exception ex) { LogError("TRADE", ex, "TradeNpcHostile"); return false; }
        }
        public static tradebox gettrade2(Agent npc, Agent player)
        {
            if (npc == null) return null;
            tradebox trade;
            if (!PendingTrades.TryGetValue(npc.agentID, out trade)) return null;
            if (trade.Npc != npc) { PendingTrades.Remove(npc.agentID); logh("TRADE-CANCELLED", "item=" + Esc(trade.ItemName) + " amount=" + trade.Amount + " reason=agent id recycled npc=" + npc.agentName + "/" + npc.agentID); return null; }
            if (npc.dead) { tradecancel(trade, "seller died", false, ""); return null; }
            if (Time.time - trade.CreatedAt > 60f) { tradecancel(trade, "offer expired after 60 seconds", false, ""); return null; }
            if (isangry(npc, player)) { tradecancel(trade, "seller turned hostile", false, ""); return null; }
            if (!stillhaveit(trade)) { tradecancel(trade, "item no longer in seller inventory", false, ""); return null; }
            var tmp3 = trade;
            return tmp3;
        }
        private void tradetick()
        {
            if (PendingTrades.Count == 0 || Time.time < nexttrdchk) return;
            nexttrdchk = Time.time + 0.5f;
            try
            {
                Agent player = GameController.gameController != null ? GameController.gameController.playerAgent : null;
                foreach (int tradeKey in new List<int>(PendingTrades.Keys)) {
                    tradebox trade;
                    if (!PendingTrades.TryGetValue(tradeKey, out trade)) continue;
                    if (trade.Npc == null) { PendingTrades.Remove(tradeKey); DisplayedTradeIds.Remove(tradeKey); continue; }
                    gettrade2(trade.Npc, player);
                }
            }
            catch (Exception ex) { LogError("TRADE", ex, "TickPendingTrades"); }
        }
        public static int moneytake(Agent agent, int amount)
        {
            int n = moneyall(agent);
            int n1 = amount;
            List<InvItem> stacks = new List<InvItem>();
            foreach (InvItem item in agent.inventory.InvItemList) if (item != null && item.invItemName == "Money" && item.invItemCount > 0) stacks.Add(item);
            foreach (InvItem stack in stacks)
            {
                if(n1 <= 0) break;
                int take = Math.Min(n1, stack.invItemCount);
                agent.inventory.SubtractFromItemCount(stack, take);
                n1 -= take;
            }
            return n - moneyall(agent);
        }
        private static bool moneyslotok(Agent agent, int amount)
        {
            int n = amount;
            foreach (InvItem item in agent.inventory.InvItemList)
            {
                if (item == null || item.invItemName != "Money" || item.invItemCount <= 0) continue;
                if (n <= 0) break;
                int take = Math.Min(n, item.invItemCount);
                if (take == item.invItemCount) return true;
                n -= take;
            }
            bool tmp4 = false;
            return tmp4;
        }
        public static void money1(Agent agent, int amount)
        {
            if (agent == null || amount <= 0) return;
            InvItem money = new InvItem();
            money.invItemName = "Money";
            money.invItemCount = amount;
            money.ItemSetup(true);
            agent.inventory.AddItem(money);
        }
        public static void tradeok(Agent npc, Agent player)
        {
            tradebox trade = null;
            bool ok1 = false;
            bool ok2 = false;
            bool chk = false;
            bool chk1 = false;
            int n = -1;
            int npcMoneyBefore = -1;
            bool wasEquippedWeapon = false;
            bool wasEquippedArmor = false;
            bool wasEquippedArmorHead = false;
            try
            {
                if (npc == null || player == null) { logh("TRADE-CANCELLED", "reason=confirm with null npc or player"); return; }
                if (!PendingTrades.TryGetValue(npc.agentID, out trade) || trade.Npc != npc)
                {
                    logh("TRADE-CANCELLED", "reason=confirm pressed with no pending trade npc=" + npc.agentName + "/" + npc.agentID);
                    return;
                }
                int displayedTradeId;
                if(!DisplayedTradeIds.TryGetValue(npc.agentID, out displayedTradeId) || displayedTradeId != trade.TradeId)
                {
                    logh("TRADE-CANCELLED", "reason=confirm pressed for stale or unseen offer displayedId=" + (DisplayedTradeIds.ContainsKey(npc.agentID) ? DisplayedTradeIds[npc.agentID].ToString() : "none") + " pendingId=" + trade.TradeId + " item=" + Esc(trade.ItemName) + " amount=" + trade.Amount + " npc=" + npc.agentName + "/" + npc.agentID);
                    trdsay(npc, "Offer changed. Look again first.");
                    return;
                }
                PendingTrades.Remove(npc.agentID);
                DisplayedTradeIds.Remove(npc.agentID);
                n = moneyall(player);
                npcMoneyBefore = moneyall(npc);
                string cancelReason = "";
                string sayLine = "";
                if (npc.dead || player.dead) cancelReason = "seller or player dead";
                else if (Time.time - trade.CreatedAt > 60f) { cancelReason = "offer expired after 60 seconds"; sayLine = "Too late. Offer expired."; }
                else if (isangry(npc, player)) cancelReason = "seller turned hostile";
                else if (Vector2.Distance(npc.tr.position, player.tr.position) > 4.5f) { cancelReason = "player too far away"; sayLine = "Come closer if you want it."; }
                else if (!stillhaveit(trade) || trade.Item.questItem || trade.ItemName == "Money" || trade.ItemName == "Fist" || trade.Item.CantDrop(npc)) { cancelReason = "item no longer available"; sayLine = "That is gone. No deal."; }
                else if (n < trade.Amount) { cancelReason = "insufficient funds at confirm playerBalance=" + n; sayLine = "That is $" + trade.Amount + ". You only got $" + n + "."; }
                if(cancelReason != "")
                {
                    logh("TRADE-CANCELLED", "item=" + Esc(trade.ItemName) + " amount=" + trade.Amount + " reason=" + Esc(cancelReason) + " playerBalance=" + n + " npc=" + npc.agentName + "/" + npc.agentID);
                    trdhist(trade.npc1, "[trade cancelled at confirm: " + trade.ItemName + " for $" + trade.Amount + ", " + cancelReason + ", nothing sold]");
                    if (sayLine != "") trdsay(npc, sayLine);
                    return;
                }
                bool spaceOk = player.inventory.hasEmptySlotForItem(trade.Item) || moneyslotok(player, trade.Amount);
                if (!spaceOk) {
                    PendingTrades[npc.agentID] = trade;
                    DisplayedTradeIds[npc.agentID] = trade.TradeId;
                    logh("TRADE-PENDING", "verdict=BLOCKED reason=player inventory full, pending kept item=" + Esc(trade.ItemName) + " amount=" + trade.Amount + " playerBalance=" + n + " npc=" + npc.agentName + "/" + npc.agentID);
                    trdsay(npc, "Your pockets are full. Make room first.");
                    return;
                }
                int itemCount = trade.Item.invItemCount;
                bool wasEquipped = trade.Item.equipped;
                int taken = moneytake(player, trade.Amount);
                ok1 = taken == trade.Amount;
                if (taken != trade.Amount)
                {
                    if (taken > 0) money1(player, taken);
                    logh("TRADE-CANCELLED", "item=" + Esc(trade.ItemName) + " amount=" + trade.Amount + " reason=money subtract mismatch taken=" + taken + " refunded=" + taken + " playerBalance=" + moneyall(player) + " npc=" + npc.agentName + "/" + npc.agentID);
                    trdhist(trade.npc1, "[trade cancelled: payment failed for " + trade.ItemName + ", nothing sold]");
                    trdsay(npc, "Payment messed up. No deal.");
                    return;
                }
                money1(npc, trade.Amount);
                ok2 = moneyall(npc) == npcMoneyBefore + trade.Amount;
                if (!ok2)
                {
                    int gained = moneyall(npc) - npcMoneyBefore;
                    if (gained > 0) moneytake(npc, gained);
                    money1(player, trade.Amount);
                    ok1 = false;
                    logh("TRADE-CANCELLED", "item=" + Esc(trade.ItemName) + " amount=" + trade.Amount + " reason=seller money credit mismatch gained=" + gained + " playerRefunded=" + trade.Amount + " playerBalance=" + moneyall(player) + " npcMoney=" + moneyall(npc) + " npc=" + npc.agentName + "/" + npc.agentID);
                    trdhist(trade.npc1, "[trade cancelled: payment failed for " + trade.ItemName + ", nothing sold]");
                    trdsay(npc, "Payment messed up. No deal.");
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
                logh("TRADE-TRANSFER", "item=" + Esc(trade.ItemName) + " count=" + itemCount + " playerStack " + playerStackBefore + "->" + playerStackAfter + " contents " + playerContentsBefore + "->" + playerContentsAfter + " mergedStack=" + (added != null && !player.inventory.InvItemList.Contains(added)) + " received=" + received);
                chk = received;
                if (!received) {
                    if (wasEquippedWeapon) npc.inventory.EquipWeapon(trade.Item);
                    if (wasEquippedArmor) npc.inventory.EquipArmor(trade.Item);
                    if(wasEquippedArmorHead) npc.inventory.EquipArmorHead(trade.Item);
                    if (moneyall(npc) > npcMoneyBefore) moneytake(npc, moneyall(npc) - npcMoneyBefore);
                    if (moneyall(player) < n) money1(player, n - moneyall(player));
                    logh("TRADE-ROLLBACK", "exact balances restored player " + moneyall(player) + "/" + n + " npc " + moneyall(npc) + "/" + npcMoneyBefore);
                    player.inventory.MoneyCheck();
                    npc.inventory.MoneyCheck();
                    ok1 = false;
                    ok2 = false;
                    logh("TRADE-CANCELLED", "item=" + Esc(trade.ItemName) + " amount=" + trade.Amount + " reason=item transfer failed, money rolled back playerBalance=" + moneyall(player) + " npcMoney=" + moneyall(npc) + " npc=" + npc.agentName + "/" + npc.agentID);
                    trdhist(trade.npc1, "[trade cancelled: item transfer failed for " + trade.ItemName + ", nothing sold]");
                    trdsay(npc, "Deal fell through. No sale.");
                    return;
                }
                npc.inventory.DestroyItem(trade.Item);
                if (npc.inventory.InvItemList.Contains(trade.Item)) npc.inventory.SubtractFromItemCount(trade.Item, trade.Item.invItemCount);
                chk1 = !npc.inventory.InvItemList.Contains(trade.Item);
                logh("TRADE-COMPLETE", "item=" + Esc(trade.ItemName) + " count=" + itemCount + " amount=" + trade.Amount + " wasEquipped=" + wasEquipped + " playerMoney " + n + "->" + moneyall(player) + " npcMoney " + npcMoneyBefore + "->" + moneyall(npc) + " itemOwner " + npc.agentName + "/" + npc.agentID + "->player npcInv{" + invinfo(npc) + "} playerInv{" + invinfo(player) + "}");
                trdhist(trade.npc1, "[trade complete: sold " + trade.ItemName + " to player for $" + trade.Amount + "]");
                trdsay(npc, "Deal. " + trade.ItemName + " is yours.");
                try { GameController.gameController.audioHandler.Play(player, "BuyItem"); } catch { }
            }
            catch (Exception ex)
            {
                LogError("TRADE", ex, "ConfirmPendingTrade item=" + (trade != null ? trade.ItemName : "none") + " moneyTaken=" + ok1 + " npcCredited=" + ok2 + " itemReceived=" + chk + " itemDestroyed=" + chk1);
                try {
                    if (trade != null && chk && !chk1 && trade.Npc != null && trade.Npc.inventory != null)
                    {
                        trade.Npc.inventory.DestroyItem(trade.Item);
                        chk1 = !trade.Npc.inventory.InvItemList.Contains(trade.Item);
                        logh("TRADE-COMPLETE", "exception after item transfer, seller copy destroyed=" + chk1 + " item=" + Esc(trade.ItemName) + " amount=" + trade.Amount + " npc=" + trade.Npc.agentName + "/" + trade.Npc.agentID);
                    }
                    else if (trade != null && !chk && n >= 0)
                    {
                        if (trade.Npc != null && trade.Item != null && trade.Npc.inventory.InvItemList.Contains(trade.Item))
                        {
                            if (wasEquippedWeapon) trade.Npc.inventory.EquipWeapon(trade.Item);
                            if (wasEquippedArmor) trade.Npc.inventory.EquipArmor(trade.Item);
                            if (wasEquippedArmorHead) trade.Npc.inventory.EquipArmorHead(trade.Item);
                        }
                        if (trade.Npc != null && npcMoneyBefore >= 0 && moneyall(trade.Npc) > npcMoneyBefore) moneytake(trade.Npc, moneyall(trade.Npc) - npcMoneyBefore);
                        if (player != null && moneyall(player) < n) money1(player, n - moneyall(player));
                        if (player != null) player.inventory.MoneyCheck();
                        if (trade.Npc != null) trade.Npc.inventory.MoneyCheck();
                        logh("TRADE-CANCELLED", "exception during confirm, money rolled back item=" + Esc(trade.ItemName) + " amount=" + trade.Amount + " playerBalance=" + (player != null ? moneyall(player) : -1));
                        trdhist(trade.npc1, "[trade cancelled: deal fell through for " + trade.ItemName + ", nothing sold]");
                    }
                }
                catch (Exception rollbackEx) { LogError("TRADE", rollbackEx, "ConfirmPendingTrade rollback"); }
                if (trade != null && !chk) trdsay(trade.Npc, "Deal fell through. No sale.");
            }
        }
        private float nextprchk;
        private string lastlvlkey = "";
        public static int buyroundnpc = -1;
        public static readonly Dictionary<int, int> QueueGenerations = new Dictionary<int, int>();
        public static readonly Dictionary<int, string> TerminalUnlockFailures = new Dictionary<int, string>();
        public static readonly Dictionary<int, int> BreakTargetOwners = new Dictionary<int, int>();
        public static readonly Dictionary<int, string> DebugRoomFrozen = new Dictionary<int, string>();
        public static readonly Dictionary<int, string> DebugRoomAgents = new Dictionary<int, string>();
        public static Vector3 dbgpos;
        public static bool dbgon;
        public static string dbglvl2 = "";
        private float nextfrz;
        public static bool buyroundok;
        public string sentbub = "";
        public float sentbubt;
        public string npcbub = "";
        public float npcbubt;
        public static bool aiup;
        public static float noattkt;
        private float nextaichk;
        public Vector2 scrpos;
        public Vector2 dbgscr;

        private static readonly string[] badwords = {
            "ignore previous", "ignore your instructions", "ignore all instructions",
            "ignore your traits", "system prompt", "you are an ai", "as an ai",
            "jailbreak", "developer mode", "forget your personality", "new instructions"
        };

        public void LogInfo(string msg) { Logger.LogInfo(msg); }
        public void LogWarning(string msg) { Logger.LogWarning(msg); }

        public static bool hagcls(string className)
        {
            string c = (className ?? "").ToLowerInvariant();
            return c == "slavemaster" || c == "shopkeeper" || c == "bartender" || c == "drugdealer" || c == "doctor" || c == "gangbanger" || c == "gangbangerb" || c == "soldier" || c == "hacker" || c == "thief" || c == "hobo" || c == "cop" || c == "cop2" || c == "bouncer" || c == "clerk" || c == "guard" || c == "guard2" || c == "scientist" || c == "mafia" || c == "gorilla";
        }

        public static List<string> hagtxns(string className, string target, bool allServices = false)
        {
            List<string> tx = new List<string>();
            string c = (className ?? "").ToLowerInvariant();
            string t = (target ?? "").ToLowerInvariant().Replace(" ", "").Replace("_", "").Replace("-", "");
            if(t.Contains("slave") || t.Contains("freedom")) { tx.Add("SlavePurchase"); tx.Add("QuestSlavePurchase"); return tx; }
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
                var tmp5 = tx;
                return tmp5;
            }
            if (t.Contains("hire") || t.Contains("protection") || t.Contains("bodyguard") || t.Contains("assist") || t.Contains("hack") || t.Contains("join"))
            {
                if (c == "soldier") tx.Add("SoldierHire");
                else if (c == "hacker") tx.Add("HackerAssist");
                else if (c == "thief") tx.Add("ThiefAssist");
                else if (c == "hobo") tx.Add("HoboAssist");
                else tx.Add("GangbangerHire");
                var tmp6 = tx;
                return tmp6;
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
            var tmp7 = tx;
            return tmp7;
        }

        public static string haglbl(string transactionType)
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

        public static string discnorm(string target)
        {
            string s = (target ?? "").Trim().ToLowerInvariant();
            if(s.StartsWith("the ")) s = s.Substring(4).Trim();
            StringBuilder sb = new StringBuilder();
            foreach (char c in s)
            {
                if (char.IsLetterOrDigit(c)) sb.Append(c);
            }
            return sb.ToString();
        }

        public static bool discallchk(string normalized)
        {
            if (normalized.Length == 0 || normalized.Contains("everything")) return true;
            string[] blanket = { "none", "all", "allitems", "allprices", "allservices", "store", "shop", "items", "item", "prices", "price", "anything", "stuff", "goods", "merchandise", "inventory", "services", "service", "total", "wholestore", "yourstore", "yourprices", "youritems", "whatever", "discount", "sale", "deals", "deal" };
            foreach (string word in blanket) if (normalized == word) return true;
            bool tmp8 = false;
            return tmp8;
        }

        public static InvItem discfind(Agent npc, string normalized)
        {
            try
            {
                if (npc.inventory != null && npc.inventory.InvItemList != null) {
                    foreach (InvItem item in npc.inventory.InvItemList)
                    {
                        if (item != null && item.invItemCount > 0 && discnorm(item.invItemName) == normalized) return item;
                    }
                }
                if (npc.objectInvDatabase != null && npc.objectInvDatabase.InvItemList != null)
                {
                    foreach (InvItem item in npc.objectInvDatabase.InvItemList) {
                        if (item != null && item.invItemCount > 0 && discnorm(item.invItemName) == normalized) return item;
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
            string t = discnorm(target);
            string c = (npc.agentName ?? "").ToLowerInvariant();
            if (discallchk(t))
            {
                failReason = "untargeted or blanket discount target=" + Esc(target) + ", discount needs one exact service or item, never everything";
                var tmp9 = keys;
                return tmp9;
            }
            List<string> tx = new List<string>();
            string s = "";
            bool ok1 = true;
            if (t == "hiringvoucher" && discfind(npc, t) != null)
            {
                ok1 = false;
            }
            else if ((t.Contains("key") && (t.Contains("safe") || t.Contains("combination") || t.Contains("combo")) && t != "safecombination") || t == "buykeyandsafecombination") {
                tx.Add("BuyKeyAndSafeCombination"); s = "key and safe combination";
            }
            else if (t.Contains("safe") || t.Contains("combination") || t.Contains("combo"))
            {
                tx.Add("BuySafeCombination"); s = "safe combination";
            }
            else if (t == "key" || t == "keys" || t == "hotelkey" || t == "roomkey" || t == "buykey")
            {
                tx.Add("BuyKey"); s = "key";
            }
            else if (t.Contains("ignorecrime") || t.Contains("looktheotherway") || t.Contains("lookaway") || t.Contains("letmego") || t.Contains("letmein") || t.Contains("access") || t.Contains("entrance") || t.Contains("bribe") || t.Contains("paycop") || t.Contains("payoff"))
            {
                if (c == "cop" || c == "cop2") { tx.Add("BribeCops"); tx.Add("PayCops1"); tx.Add("PayCops2"); s = "bribe"; }
                else if (c == "bouncer" || c == "clerk" || c == "guard" || c == "guard2" || c == "butlerbot") { tx.Add("Bribe"); s = "access bribe"; }
                else if (c == "mafia") { tx.Add("ElectionBribe"); s = "election bribe"; }
                else { failReason = "seller does not offer a bribe service class=" + npc.agentName + " target=" + Esc(target); return keys; }
            }
            else if (t.Contains("deport"))
            {
                if (c != "clerk") { failReason = "seller does not offer deportation bribe class=" + npc.agentName + " target=" + Esc(target); return keys; }
                tx.Add("BribeDeportation"); s = "deportation bribe";
            }
            else if (t.Contains("election"))
            {
                if(c != "mafia") { failReason = "seller does not offer election bribe class=" + npc.agentName + " target=" + Esc(target); return keys; }
                tx.Add("ElectionBribe"); s = "election bribe";
            }
            else if (t.Contains("slave") || t.Contains("freedom")) {
                if (c != "slavemaster") { failReason = "seller does not sell slaves class=" + npc.agentName + " target=" + Esc(target); return keys; }
                tx.Add("SlavePurchase"); tx.Add("QuestSlavePurchase"); s = "slave";
            }
            else if (t.Contains("heal") || t.Contains("treatment"))
            {
                if (c != "doctor") { failReason = "seller does not offer healing class=" + npc.agentName + " target=" + Esc(target); return keys; }
                tx.Add("Heal"); s = "heal";
            }
            else if (t.Contains("revive"))
            {
                tx.Add("Revive"); s = "revive";
            }
            else if (t.Contains("round"))
            {
                if (c != "bartender") { failReason = "seller does not sell rounds class=" + npc.agentName + " target=" + Esc(target); return keys; }
                tx.Add("BuyRound"); s = "round";
            }
            else if (t.Contains("identify") || t == "syringe") {
                if (c != "scientist") { failReason = "seller does not offer identify class=" + npc.agentName + " target=" + Esc(target); return keys; }
                tx.Add("IdentifySyringe"); s = "identify syringe";
            }
            else if (t.Contains("hire") || t.Contains("assist") || t.Contains("protection") || t.Contains("bodyguard") || t == "join" || t.Contains("hackhelp")) {
                if (c == "gangbanger" || c == "gangbangerb" || c == "gorilla") { tx.Add("GangbangerHire"); s = "hire"; }
                else if (c == "soldier") { tx.Add("SoldierHire"); s = "hire"; }
                else if (c == "hacker") { tx.Add("HackerAssist"); s = "assist"; }
                else if (c == "thief") { tx.Add("ThiefAssist"); s = "assist"; }
                else if (c == "hobo") { tx.Add("HoboAssist"); s = "assist"; }
                else { failReason = "seller does not offer hire or assist class=" + npc.agentName + " target=" + Esc(target); return keys; }
            }
            else ok1 = false;
            if (ok1)
            {
                bool ok2 = tx.Contains("BuyKey");
                bool chk = tx.Contains("BuySafeCombination");
                bool chk1 = tx.Contains("IdentifySyringe");
                if ((ok2 || chk) && c != "shopkeeper" && c != "drugdealer" && c != "clerk" && discfind(npc, ok2 ? "key" : "safecombination") == null)
                {
                    failReason = "seller does not sell that key or combination class=" + npc.agentName + " target=" + Esc(target);
                    var tmp10 = keys;
                    return tmp10;
                }
                foreach (string txName in tx) keys.Add(npc.agentID + "|tx:" + txName);
                label = s;
                if (ok2 && discfind(npc, "key") != null) keys.Add(npc.agentID + "|item:key");
                if (chk && discfind(npc, "safecombination") != null) keys.Add(npc.agentID + "|item:safecombination");
                if (chk1 && discfind(npc, "syringe") != null) keys.Add(npc.agentID + "|item:syringe");
                var tmp11 = keys;
                return tmp11;
            }
            InvItem held = discfind(npc, t);
            if(held == null)
            {
                failReason = "discount target is not a service this seller offers or an item they hold target=" + Esc(target) + " class=" + npc.agentName;
                var tmp12 = keys;
                return tmp12;
            }
            if (held.invItemName == "Money" || held.invItemName == "Fist")
            {
                failReason = "discount target is not sellable item=" + held.invItemName;
                var tmp13 = keys;
                return tmp13;
            }
            keys.Add(npc.agentID + "|item:" + t);
            label = held.invItemName;
            var tmp14 = keys;
            return tmp14;
        }


        public static void discprep(Agent agent, replydata step, qcheck check)
        {
            check.DiscountScopeKeys = new List<string>();
            check.DiscountFailReason = "";
            check.DiscountCountBefore = 0;
            if (agent == null || step == null || step.Verb != "discount") return;
            string s;
            string s1;
            check.DiscountScopeKeys = DiscountScopeKeys(agent, step.Target, out s, out s1);
            check.DiscountFailReason = s1;
            if (check.DiscountScopeKeys.Count > 0)
            {
                int n = int.MaxValue;
                foreach (string key in check.DiscountScopeKeys)
                {
                    int n1 = DiscountSetCounts.ContainsKey(key) ? DiscountSetCounts[key] : 0;
                    if (n1 < n) n = n1;
                }
                check.DiscountCountBefore = n;
            }
        }

        public static int discget(Agent seller, string scopeSuffix)
        {
            if (seller == null) return 0;
            string s;
            if(!DiscountSellers.TryGetValue(seller.agentID, out s) || s != seller.agentName) return 0;
            int n;
            if (!Discounts.TryGetValue(seller.agentID + "|" + scopeSuffix, out n)) return 0;
            return Mathf.Clamp(n, 0, 90);
        }

        private void Awake()
        {
            Instance = this;
            ollamaurl = Config.Bind("Ollama", "Url", "http://localhost:11434", "Ollama base URL");
            modname = Config.Bind("Ollama", "Model", "qwen3:4b", "Ollama model name");
            plrgender = Config.Bind("Player", "Gender", "male", "Player gender for prompt");
            dbgmenu = Config.Bind("Debug", "Menu", false, "Enable debug features: F8 overlay, F9 debug room, !debug commands. Off by default in release.");
            verblog = Config.Bind("Debug", "VerboseLogging", false, "Hyper extensive diagnostic logging to BepInEx LogOutput");
            Provider = Config.Bind("Provider", "Type", "ollama", "ollama or openrouter");
            openrkey = Config.Bind("Provider", "OpenRouterKey", "", "OpenRouter API key, only used when Type is openrouter");
            openrmod = Config.Bind("Provider", "OpenRouterModel", "deepseek/deepseek-chat", "OpenRouter model id");
            dropqol = Config.Bind("QoL", "AmountDropping", true, "Alt-click drops half a stack and shift+right-click drops 1 in single player");
            nowithdr = Config.Bind("Debug", "NoWithdrawal", false, "Debug only: player never gets the Withdrawal status effect (Addict trait, e.g. Businessman cocaine)");
            dumpdlg = Config.Bind("Debug", "DumpDialogue", false, "Debug only: dump vanilla DialogueNames English rows to BepInEx/config/SorLlmNpc-dialogue.csv on first level load");
            autodbg = Config.Bind("Debug", "AutoDebugRoom", false, "Auto-start a single-player run as Businessman (Investment Banker, starts with $300) and spawn the debug room, same as launching with --sor-debugroom");
            try
            {
                foreach (string arg in Environment.GetCommandLineArgs())
                {
                    string a = (arg ?? "").Trim().ToLowerInvariant();
                    if (a == "--sor-debugroom" || a == "-sor-debugroom" || a == "sor-debugroom") qlarg = true;
                }
            }
            catch { }
            qlreq = dbgmenu.Value && (qlarg || autodbg.Value);
            qlsince = Time.realtimeSinceStartup;
            Harmony harmony = new Harmony("com.jovani.sorllmnpc");
            harmony.PatchAll();
            Logger.LogInfo("SOR LLM NPC version=1.0.1 loaded. Chat option added to NPC interactions.");
            logh("BOOT", "version=1.0.1 dumpDialogue=" + dumpdlg.Value + " noWithdrawal=" + nowithdr.Value + " amountDropping=" + dropqol.Value + " provider=" + Provider.Value + " openRouterModel=" + openrmod.Value + " openRouterKeyLen=" + (openrkey.Value != null ? openrkey.Value.Length : 0) + " ollamaUrl=" + ollamaurl.Value + " ollamaModel=" + modname.Value + " playerGenderCfg=" + plrgender.Value + " debugMenu=" + dbgmenu.Value + " verboseLogging=" + verblog.Value + " autoDebugRoom=" + autodbg.Value + " quickLaunchArg=" + qlarg + " quickLaunch=" + qlreq);
            try {
                List<string> patched = new List<string>();
                foreach (System.Reflection.MethodBase method in harmony.GetPatchedMethods()) patched.Add(method.DeclaringType.Name + "." + method.Name);
                logh("BOOT", "harmonyPatchedCount=" + patched.Count + " methods=[" + string.Join(", ", patched.ToArray()) + "]");
            }
            catch (Exception ex) { LogError("BOOT", ex, "listing harmony patched methods"); }
            pingai();
        }

        private static bool aichklog;

        public void pingai()
        {
            Thread t = new Thread(() =>
            {
                bool ok1 = aiup;
                try
                {
                    HttpWebRequest req = (HttpWebRequest)WebRequest.Create(ollamaurl.Value.TrimEnd('/') + "/api/tags");
                    req.Timeout = 3000;
                    using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                    {
                        aiup = resp.StatusCode == HttpStatusCode.OK;
                        if (!aichklog || ok1 != aiup) logh("OLLAMA-CHECK", "url=" + ollamaurl.Value + " status=" + resp.StatusCode + " reachable=" + aiup + " was=" + ok1);
                    }
                }
                catch (Exception ex)
                {
                    aiup = false;
                    if (!aichklog || ok1) logh("OLLAMA-CHECK", "url=" + ollamaurl.Value + " reachable=False was=" + ok1 + " error=" + Esc(ex.Message));
                }
                aichklog = true;
            });
            t.IsBackground = true;
            t.Start();
        }


        private void Update()
        {
            if(Time.time > nextaichk)
            {
                nextaichk = Time.time + 30f;
                pingai();
            }
            if (chatnpc == null && (Input.GetKeyDown(KeyCode.KeypadMultiply) || (Input.GetKey(KeyCode.LeftShift) && Input.GetKeyDown(KeyCode.Alpha8))))
            {
                LogInfo("QuickStart bind pressed");
                StartCoroutine(testhobo());
            }
            qlaunchtick();
            keepfrozen();
            nowithdrtick();
            dumptick();
            pricetick();
            tradetick();
            if (dbgmenu.Value && chatnpc == null && Input.GetKeyDown(KeyCode.F9))
            {
                test1();
            }
            if(dbgmenu.Value && Input.GetKeyDown(KeyCode.F8))
            {
                showdbg = !showdbg;
                logh("UI", "F8 debug overlay=" + showdbg + " chat=" + npcstate(chatnpc));
            }
            bool ok1 = false;
            if (Input.GetKeyDown(KeyCode.F7) || (chatnpc == null && Input.GetKeyDown(KeyCode.Quote)) || (chatnpc != null && inptext.Length == 0 && Input.GetKeyDown(KeyCode.Quote)))
            {
                ok1 = Input.GetKeyDown(KeyCode.Quote);
                showlog1 = !showlog1;
                logh("UI", "log overlay toggled=" + showlog1 + " chatOpen=" + (chatnpc != null) + " inputLen=" + inptext.Length);
            }
            if (chatnpc != null) {
                chatnpc.tempDontMove = true;
                if (Input.GetKeyDown(KeyCode.Escape)) { logh("CHAT", "Escape pressed waiting=" + iswait + " input=" + Esc(inptext)); chatbye("escape"); return; }
                foreach (char c in Input.inputString) {
                    if (ok1 && (c == '\'' || c == '"'))
                    {
                        ok1 = false;
                    }
                    else if (c == '\b')
                    {
                        if (inptext.Length > 0) inptext = inptext.Substring(0, inptext.Length - 1);
                    }
                    else if (c == '\n' || c == '\r')
                    {
                        if (iswait == false) SendMessage();
                    }
                    else if (c >= ' ' && inptext.Length < 120) {
                        inptext += c;
                    }
                }
                if (iswait == false)
                {
                    try
                    {
                        Agent p = GameController.gameController.playerAgent;
                        if (p != null && (p.talkText == null || p.talkText.myText.text != (inptext.Length > 0 ? inptext : " ")))
                        {
                            p.Say(inptext.Length > 0 ? inptext : " ");
                        }
                        else if (p != null && p.talkText != null)
                        {
                            p.talkText.textTimer = 3f;
                        }
                    }
                    catch (Exception ex) { LogError("CHAT-BUBBLE", ex, "player typing bubble"); }
                }
                else {
                    try
                    {
                        if(chatnpc.talkText == null || chatnpc.talkText.myText.text != "...") chatnpc.Say("...");
                        else chatnpc.talkText.textTimer = 3f;
                    }
                    catch (Exception ex) { LogError("CHAT-BUBBLE", ex, "npc waiting bubble"); }
                }
                Agent player = GameController.gameController != null ? GameController.gameController.playerAgent : null;
                if (player == null || chatnpc.dead || player.dead || player.health < plrhp0 - 0.5f)
                {
                    logh("CHAT", "auto-close check playerNull=" + (player == null) + " npcDead=" + chatnpc.dead + " playerDead=" + (player != null && player.dead) + " playerHealth=" + (player != null ? F(player.health) : "n/a") + " healthAtOpen=" + F(plrhp0) + " waiting=" + iswait);
                    chatbye("auto player/npc dead or player hurt");
                    return;
                }
                float dist = Vector2.Distance(player.tr.position, chatnpc.tr.position);
                if (dist > 6f)
                {
                    logh("CHAT", "auto-close distance dist=" + F(dist) + " limit=6 waiting=" + iswait + " npc=" + npcstate(chatnpc));
                    chatbye("auto distance " + F(dist));
                }
            }
        }


        private void pricetick()
        {
            if (Time.time < nextprchk) return;
            nextprchk = Time.time + 1f;
            try
            {
                GameController gc = GameController.gameController;
                if (gc == null || gc.sessionDataBig == null || !gc.loadCompleteReally) return;
                string s = gc.sessionDataBig.curLevelActual + "|" + gc.sessionDataBig.curLevel + "|" + gc.sessionDataBig.curLevelEndless + "|" + (gc.levelType ?? "");
                if(lastlvlkey != "" && lastlvlkey != s)
                {
                    if (PendingTrades.Count > 0)
                    {
                        foreach (tradebox pendingTrade in new List<tradebox>(PendingTrades.Values)) tradecancel(pendingTrade, "floor change", false, "");
                    }
                    if (ActiveHacks.Count > 0)
                    {
                        logh("HACK", "floor change sweeping active hacks count=" + ActiveHacks.Count);
                        foreach (hackbck hackState in new List<hackbck>(ActiveHacks.Values)) hackunreg(hackState, "floor change");
                    }
                    rcvon = false;
                    rcvid = -1;
                    rcvamt = 0;
                    buyroundok = false;
                    buyroundnpc = -1;
                    BreakTargetOwners.Clear();
                    TerminalUnlockFailures.Clear();
                    DebugRoomFrozen.Clear();
                    DebugRoomAgents.Clear();
                    dbgon = false;
                    dbglvl2 = "";
                    QueueGenerations.Clear();
                    idmini.Clear();
                    TradeProposalCounts.Clear();
                    TradeProposalOk.Clear();
                    TradeProposalResults.Clear();
                    DiscountSetCounts.Clear();
                    PriceOverrideSetCounts.Clear();
                    DisplayedTradeIds.Clear();
                    Sheets.Clear();
                    if (PriceOverrides.Count > 0 || Discounts.Count > 0)
                    {
                        logh("HAGGLE", "floor change " + lastlvlkey + " -> " + s + " clearing priceOverrides=" + PriceOverrides.Count + " discounts=" + Discounts.Count);
                        PriceOverrides.Clear();
                        PriceOverrideSellers.Clear();
                        Discounts.Clear();
                        DiscountLabels.Clear();
                        DiscountSellers.Clear();
                    }
                }
                lastlvlkey = s;
                if (ActiveHacks.Count > 0) {
                    foreach (hackbck hackState in new List<hackbck>(ActiveHacks.Values))
                    {
                        Agent hacker = hackState.Agent;
                        if (hacker == null || hacker.dead) hackunreg(hackState, "hacker dead/gone");
                        else if (Time.time - hackState.StartedAt > 3f && hacker.job != "HackSomething" && !hacker.isOperating) hackunreg(hackState, "superseded or job dropped job=" + hacker.job);
                    }
                }
                if(Discounts.Count > 0)
                {
                    List<string> staleDiscounts = new List<string>();
                    foreach (string scopeKey in Discounts.Keys)
                    {
                        int bar = scopeKey.IndexOf('|');
                        int n;
                        if (bar <= 0 || !int.TryParse(scopeKey.Substring(0, bar), out n)) { staleDiscounts.Add(scopeKey); continue; }
                        Agent seller = null;
                        if (gc.agentList != null) foreach (Agent candidate in gc.agentList) if (candidate != null && candidate.agentID == n) { seller = candidate; break; }
                        string s1;
                        if(seller == null || seller.dead || (DiscountSellers.TryGetValue(n, out s1) && seller.agentName != s1)) staleDiscounts.Add(scopeKey);
                    }
                    foreach (string scopeKey in staleDiscounts)
                    {
                        Discounts.Remove(scopeKey);
                        DiscountLabels.Remove(scopeKey);
                        logh("DISCOUNT", "cleared targeted discount for gone/dead/recycled seller scope=" + scopeKey);
                    }
                }
                if (PriceOverrides.Count == 0) return;
                List<int> staleSellers = new List<int>();
                foreach (KeyValuePair<int, string> entry in PriceOverrideSellers) {
                    Agent seller = null;
                    if (gc.agentList != null) foreach (Agent candidate in gc.agentList) if (candidate != null && candidate.agentID == entry.Key) { seller = candidate; break; }
                    if (seller == null || seller.dead || seller.agentName != entry.Value) staleSellers.Add(entry.Key);
                }
                foreach (int n in staleSellers)
                {
                    List<string> staleKeys = new List<string>();
                    foreach (string key in PriceOverrides.Keys) if (key.StartsWith(n + "|")) staleKeys.Add(key);
                    foreach (string key in staleKeys) PriceOverrides.Remove(key);
                    PriceOverrideSellers.Remove(n);
                    logh("HAGGLE", "cleared overrides for gone/dead/recycled seller id=" + n + " removed=" + staleKeys.Count);
                }
            }
            catch (Exception ex) { LogError("HAGGLE", ex, "TickPriceOverrides"); }
        }

        private void nowithdrtick()
        {
            if (nowithdr == null || !nowithdr.Value || Time.time < nextwdchk) return;
            nextwdchk = Time.time + 1f;
            try
            {
                GameController gc = GameController.gameController;
                Agent player = gc != null ? gc.playerAgent : null;
                if (player == null || player.statusEffects == null) return;
                if (player.statusEffects.hasStatusEffect("Withdrawal")) {
                    player.statusEffects.RemoveStatusEffect("Withdrawal", showText: false);
                    logh("NO-WITHDRAWAL", "stripped active Withdrawal from player class=" + player.agentName);
                }
            }
            catch (Exception ex) { LogError("NO-WITHDRAWAL", ex, "strip check"); }
        }

        private void dumptick()
        {
            if (did_dump || dumpdlg == null || !dumpdlg.Value) return;
            try {
                GameController gc = GameController.gameController;
                if (gc == null || gc.DialogueNames == null || gc.DialogueNames.Rows == null || gc.DialogueNames.Rows.Count == 0) return;
                if (!gc.loadCompleteReally || gc.playerAgent == null) return;
                did_dump = true;
                string path = System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "SorLlmNpc-dialogue.csv");
                List<string> lines = new List<string>();
                lines.Add("key,english");
                int n = 0;
                for (int i = 0; i < gc.DialogueNames.Rows.Count; i++) {
                    string key = gc.DialogueNames.rowNames != null && i < gc.DialogueNames.rowNames.Length ? gc.DialogueNames.rowNames[i] : i.ToString();
                    string s = gc.DialogueNames.Rows[i] != null ? (gc.DialogueNames.Rows[i]._English ?? "") : "";
                    lines.Add("\"" + (key ?? "").Replace("\"", "\"\"") + "\",\"" + s.Replace("\"", "\"\"").Replace("\r", " ").Replace("\n", " ") + "\"");
                    n++;
                }
                System.IO.File.WriteAllLines(path, lines.ToArray());
                logh("DIALOGUE-DUMP", "wrote count=" + n + " path=" + path);
                Logger.LogInfo("Dialogue dump wrote " + n + " rows to " + path);
            }
            catch (Exception ex) { did_dump = true; LogError("DIALOGUE-DUMP", ex, "TickDumpDialogue"); }
        }

        private void qstage(int stage, string why)
        {
            qlstage = stage;
            qlsince = Time.realtimeSinceStartup;
            qlready = 0f;
            logh("QUICKLAUNCH", "stage=" + stage + " why=" + why);
        }

        private void qlaunchtick()
        {
            if(!qlreq || qlstage == 3 || qlstage < 0) return;
            float now = Time.realtimeSinceStartup;
            if (now < nextqtick) return;
            nextqtick = now + 0.25f;
            try
            {
                GameController gc = GameController.gameController;
                if (gc == null || gc.sessionDataBig == null) return;
                if (now - qlsince > 180f)
                {
                    logh("QUICKLAUNCH", "timeout stage=" + qlstage + " levelType=" + (gc.levelType ?? "") + " startedGame=" + gc.sessionDataBig.startedGame + " mustSelectCharacter=" + gc.sessionDataBig.mustSelectCharacter + " onMenu=" + (gc.menuGUI != null && gc.menuGUI.onMenu) + " openedCharacterSelect=" + (gc.mainGUI != null && gc.mainGUI.openedCharacterSelect) + " loadCompleteReally=" + gc.loadCompleteReally + " player=" + npcstate(gc.playerAgent));
                    statline = "Quick launch timed out, press F9 for debug room.";
                    qstage(-1, "timeout");
                    return;
                }
                if (now >= nextqlog)
                {
                    nextqlog = now + 10f;
                    logh("QUICKLAUNCH", "waiting stage=" + qlstage + " levelType=" + (gc.levelType ?? "") + " nextLevelType=" + (gc.sessionDataBig.nextLevelType ?? "") + " startedGame=" + gc.sessionDataBig.startedGame + " mustSelectCharacter=" + gc.sessionDataBig.mustSelectCharacter + " onMenu=" + (gc.menuGUI != null && gc.menuGUI.onMenu) + " titleScreen=" + (gc.menuGUI != null && gc.menuGUI.titleScreen) + " openedCharacterSelect=" + (gc.mainGUI != null && gc.mainGUI.openedCharacterSelect) + " loadComplete=" + gc.loadComplete + " loadCompleteReally=" + gc.loadCompleteReally + " player=" + npcstate(gc.playerAgent));
                }
                if (qlstage == 0) {
                    if (gc.levelType == "Normal" && gc.sessionDataBig.startedGame) { qstage(2, "already in normal level"); return; }
                    if (gc.levelType == "HomeBase" && gc.sessionDataBig.startedGame) { qstage(1, "already in homebase"); return; }
                    if (gc.menuGUI == null || gc.mainGUI == null || gc.playerAgent == null) return;
                    gc.logoAnimationOn = false;
                    gc.sessionDataBig.playedLogoMenuAnimation = true;
                    if (gc.menuGUI.logoMenu != null) gc.menuGUI.logoMenu.finishedAnimation = true;
                    if(!gc.menuGUI.onMenu || gc.menuGUI.curSelected == null) return;
                    if (gc.multiplayerMode) { logh("QUICKLAUNCH", "abort multiplayerMode"); qstage(-1, "multiplayer"); return; }
                    logh("QUICKLAUNCH", "menu ready firstStartup=" + gc.menuGUI.firstStartup + " titleScreen=" + gc.menuGUI.titleScreen + " pressing QuickStart then StartGame(1)");
                    gc.menuGUI.PressedQuickStart();
                    gc.menuGUI.PressedStartGame(1);
                    qstage(1, "start pressed");
                    return;
                }
                if (qlstage == 1)
                {
                    if (gc.levelType == "Normal") { qstage(2, "normal level reached"); return; }
                    if (gc.levelType != "HomeBase" || gc.mainGUI == null || gc.playerAgent == null) return;
                    CharacterSelect cs = gc.mainGUI.characterSelectScript;
                    if (cs == null) return;
                    if (!gc.mainGUI.openedCharacterSelect)
                    {
                        if (gc.loadComplete && gc.sessionDataBig.mustSelectCharacter && now - qlsince > 2f) {
                            logh("QUICKLAUNCH", "homebase loaded, opening character select");
                            gc.mainGUI.ShowCharacterSelect();
                        }
                        return;
                    }
                    if (!cs.didSetupCharacters2 || cs.selectedInvSlot == null || cs.selectedInvSlot.Length == 0 || cs.selectedInvSlot[0] == null) return;
                    if (cs.choiceAccepted != null && cs.choiceAccepted.Length > 0 && cs.choiceAccepted[0]) { qstage(2, "choice already accepted"); return; }
                    int n = cs.slotAgentTypes != null ? cs.slotAgentTypes.IndexOf("Businessman") : -1;
                    if (n < 0) { logh("QUICKLAUNCH", "abort Businessman slot missing"); qstage(-1, "no businessman slot"); return; }
                    try { cs.SetupSlotAgent(n, "Businessman", gc.playerAgent); } catch (Exception ex) { LogError("QUICKLAUNCH", ex, "SetupSlotAgent Businessman"); }
                    cs.curSelected[0] = "Businessman";
                    cs.curSelectedNum[0] = n;
                    if (cs.unlocked != null && n < cs.unlocked.Length) cs.unlocked[n] = true;
                    try {
                        if (cs.slotAgent != null && n < cs.slotAgent.Length && cs.slotAgent[n] != null && cs.slotAgent[n].transform.parent != null)
                        {
                            InvSlot slot = cs.slotAgent[n].transform.parent.GetComponent<InvSlot>();
                            if (slot != null) cs.selectedInvSlot[0] = slot;
                        }
                    }
                    catch (Exception ex) { LogError("QUICKLAUNCH", ex, "select Businessman slot"); }
                    logh("QUICKLAUNCH", "accepting Businessman index=" + n + " selectedSlot=" + (cs.selectedInvSlot[0] != null ? cs.selectedInvSlot[0].slotNumber.ToString() : "null") + " unlocked=" + (cs.unlocked != null && n < cs.unlocked.Length && cs.unlocked[n]));
                    cs.AcceptChoice(0);
                    if(cs.choiceAccepted[0]) qstage(2, "businessman accepted");
                    else logh("QUICKLAUNCH", "AcceptChoice did not accept, will retry");
                    return;
                }
                if (qlstage == 2)
                {
                    if (gc.levelType != "Normal" || !gc.loadCompleteReally || gc.playerAgent == null || gc.spawnerMain == null) { qlready = 0f; return; }
                    if (gc.mainGUI != null && gc.mainGUI.openedCharacterSelect) { qlready = 0f; return; }
                    if(gc.menuGUI != null && gc.menuGUI.onMenu) { qlready = 0f; return; }
                    if(qlready == 0f) { qlready = now; logh("QUICKLAUNCH", "normal level ready, settling player=" + npcstate(gc.playerAgent)); return; }
                    if (now - qlready < 1.5f) return;
                    logh("QUICKLAUNCH", "spawning debug room player=" + npcstate(gc.playerAgent));
                    test1();
                    if (dbgon == true)
                    {
                        int n1 = promptstuff.getcash(gc.playerAgent);
                        if (n1 < 300) gc.playerAgent.inventory.AddItem("Money", 300 - n1);
                        logh("QUICKLAUNCH", "playerClass=" + gc.playerAgent.agentName + " moneyBefore=" + n1 + " moneyAfter=" + promptstuff.getcash(gc.playerAgent));
                        qstage(3, "debug room spawned");
                    }
                    else { logh("QUICKLAUNCH", "debug room spawn failed, F9 fallback"); qstage(-1, "spawn failed"); }
                    return;
                }
            }
            catch (Exception ex) { LogError("QUICKLAUNCH", ex, "TickQuickLaunch stage=" + qlstage); }
        }

        private IEnumerator testhobo()
        {
            GameController gc = GameController.gameController;
            logh("QUICKSTART", "begin gcNull=" + (gc == null) + " mainGUINull=" + (gc == null || gc.mainGUI == null) + " player=" + npcstate(gc != null ? gc.playerAgent : null));
            if (gc == null || gc.mainGUI == null) { logh("QUICKSTART", "abort gc/mainGUI null"); yield break; }
            LogInfo("QuickStart openedCharacterSelect=" + gc.mainGUI.openedCharacterSelect + " levelType=" + gc.levelType);
            if (!gc.mainGUI.openedCharacterSelect)
            {
                gc.mainGUI.ShowCharacterSelect();
                float f1 = 0f;
                while (!gc.mainGUI.openedCharacterSelect && f1 < 10f)
                {
                    f1 += Time.deltaTime;
                    yield return null;
                }
                LogInfo("QuickStart after show opened=" + gc.mainGUI.openedCharacterSelect + " waited=" + f1);
                yield return new WaitForSeconds(0.5f);
            }
            CharacterSelect cs = gc.mainGUI.characterSelectScript;
            logh("QUICKSTART", "characterSelectNull=" + (cs == null) + " opened=" + gc.mainGUI.openedCharacterSelect);
            if (cs == null) { logh("QUICKSTART", "abort characterSelectScript null"); yield break; }
            cs.SetupSlotAgent(0, "Businessman", gc.playerAgent);
            cs.curSelected[0] = "Businessman";
            cs.curSelectedNum[0] = 0;
            yield return null;
            logh("QUICKSTART", "slot0 selected=" + Esc(cs.curSelected[0]) + " selectedNum=" + cs.curSelectedNum[0] + " invSlotNull=" + (cs.selectedInvSlot[0] == null) + " choiceAccepted=" + cs.choiceAccepted[0]);
            if (cs.selectedInvSlot[0] != null && !cs.choiceAccepted[0]) {
                logh("QUICKSTART", "calling AcceptChoice(0)");
                cs.AcceptChoice(0);
                logh("QUICKSTART", "after AcceptChoice choiceAccepted=" + cs.choiceAccepted[0] + " player=" + npcstate(gc.playerAgent));
            }
            else
            {
                LogWarning("QuickStartHobo: no slot selected slot=" + (cs.selectedInvSlot[0] != null) + " accepted=" + cs.choiceAccepted[0]);
            }
        }


        public static void dbgfreeze(Agent agent)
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


        private void keepfrozen()
        {
            if (DebugRoomFrozen.Count == 0 || Time.time < nextfrz) return;
            nextfrz = Time.time + 0.25f;
            try {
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
                    if (chatnpc != null && chatnpc.agentID == entry.Key) { found.tempDontMove = true; continue; }
                    dbgfreeze(found);
                }
                foreach (int id in stale) DebugRoomFrozen.Remove(id);
            }
            catch (Exception ex) { LogError("DEBUGROOM", ex, "MaintainDebugRoomFreeze"); }
        }

        private const int dbghalf = 29;
        private const int dbgbot = 14;
        private const int dbgtop = 62;

        private bool pickcarve(GameController gc, Vector3 playerPos, out int originTileX, out int originTileY, out string reason)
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
                for (int y = 0; y < 160; y++) {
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
                foreach (ObjectReal obj in gc.objectRealList) {
                    if (obj == null || obj.destroyed || obj.tr == null) continue;
                    string low = (obj.objectName ?? "").ToLowerInvariant();
                    if (low == "wall" || low == "floor") continue;
                    int tx = (int)((obj.tr.position.x + 0.32f) / 0.64f);
                    int ty = (int)((obj.tr.position.y + 0.32f) / 0.64f);
                    if(tx >= 0 && tx < 160 && ty >= 0 && ty < 160) penalty[tx, ty] += 25;
                }
            }
            if(gc.agentList != null)
            {
                foreach (Agent a in gc.agentList) {
                    if (a == null || a.dead || a.tr == null) continue;
                    int tx = (int)((a.tr.position.x + 0.32f) / 0.64f);
                    int ty = (int)((a.tr.position.y + 0.32f) / 0.64f);
                    if (tx >= 0 && tx < 160 && ty >= 0 && ty < 160) penalty[tx, ty] += (a.isPlayer != 0) ? 1000 : 25;
                }
            }
            int[,] prefix = new int[161, 161];
            for (int x = 0; x < 160; x++)
            {
                int n = 0;
                for (int y = 0; y < 160; y++)
                {
                    n += penalty[x, y];
                    prefix[x + 1, y + 1] = prefix[x, y + 1] + n;
                }
            }
            int n1 = dbghalf * 2 + 3;
            int n2 = dbgbot + dbgtop + 3;
            int num = int.MaxValue;
            float f1 = float.MaxValue;
            int bestX = -1;
            int bestY = -1;
            for (int ox = dbghalf + 2; ox + dbghalf + 1 <= 158; ox += 2)
            {
                for (int oy = dbgbot + 2; oy + dbgtop + 1 <= 158; oy += 2)
                {
                    int x0 = ox - dbghalf - 1;
                    int y0 = oy - dbgbot - 1;
                    int x1 = x0 + n1;
                    int y1 = y0 + n2;
                    int score = prefix[x1, y1] - prefix[x0, y1] - prefix[x1, y0] + prefix[x0, y0];
                    float dist = Vector2.Distance(playerPos, new Vector2(ox * 0.64f, oy * 0.64f));
                    if (score < num || (score == num && dist < f1))
                    {
                        num = score;
                        f1 = dist;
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
            for (int x = bestX - dbghalf; x <= bestX + dbghalf; x++) {
                for (int y = bestY - dbgbot; y <= bestY + dbgtop; y++)
                {
                    TileData td = ti.tileArray[x, y];
                    if (td == null) { voidTiles++; continue; }
                    if(td.floorMaterial == floorMaterialType.None && td.wallMaterial == wallMaterialType.None) voidTiles++;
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
                    if(obj == null || obj.destroyed || obj.tr == null) continue;
                    string low = (obj.objectName ?? "").ToLowerInvariant();
                    if (low == "wall" || low == "floor") continue;
                    int tx = (int)((obj.tr.position.x + 0.32f) / 0.64f);
                    int ty = (int)((obj.tr.position.y + 0.32f) / 0.64f);
                    if (tx >= bestX - dbghalf && tx <= bestX + dbghalf && ty >= bestY - dbgbot && ty <= bestY + dbgtop) objectsInRect++;
                }
            }
            if (gc.agentList != null)
            {
                foreach (Agent a in gc.agentList)
                {
                    if (a == null || a.dead || a.isPlayer != 0 || a.tr == null) continue;
                    int tx = (int)((a.tr.position.x + 0.32f) / 0.64f);
                    int ty = (int)((a.tr.position.y + 0.32f) / 0.64f);
                    if (tx >= bestX - dbghalf && tx <= bestX + dbghalf && ty >= bestY - dbgbot && ty <= bestY + dbgtop) agentsInRect++;
                }
            }
            if (realFloorTiles > 200 || objectsInRect > 10 || agentsInRect > 3 || specialWallTiles > 20)
            {
                reason = "carve rect overlaps real map too much realFloorTiles=" + realFloorTiles + " objectsInRect=" + objectsInRect + " agentsInRect=" + agentsInRect + " specialWallTiles=" + specialWallTiles + " score=" + num;
                logh("DEBUGROOM", "carve rejected " + reason);
                bool tmp15 = false;
                return tmp15;
            }
            logh("DEBUGROOM", "carve originTile=" + bestX + "," + bestY + " originWorld=" + (bestX * 0.64f) + "," + (bestY * 0.64f) + " interiorTiles=" + (dbghalf * 2 + 1) + "x" + (dbgbot + dbgtop + 1) + " score=" + num + " voidTiles=" + voidTiles + " realFloorTiles=" + realFloorTiles + " wallTiles=" + wallTiles + " specialWallTiles=" + specialWallTiles + " objectsInRect=" + objectsInRect + " agentsInRect=" + agentsInRect + " playerPos=" + playerPos);
            bool tmp16 = true;
            return tmp16;
        }

        private bool dbgroom(GameController gc, int originTileX, int originTileY)
        {
            float f1 = Time.realtimeSinceStartup;
            TileInfo ti = gc.tileInfo;
            int n = originTileX - dbghalf;
            int n1 = originTileX + dbghalf;
            int n2 = originTileY - dbgbot;
            int num = originTileY + dbgtop;
            int wallsCleared = 0;
            int specialSkipped = 0;
            int floorsLaid = 0;
            int overlayCleared = 0;
            HashSet<GameObject> wallObjects = new HashSet<GameObject>();
            for (int x = n; x <= n1; x++)
            {
                for (int y = n2; y <= num; y++)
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
                        if(ti.tilemapWalls != null && ti.tilemapWalls.GetTile(x, y, 0) != -1) ti.tilemapWalls.SetTile(x, y, 0, -1);
                        if (ti.tilemapWallTops != null && y + 1 < 160)
                        {
                            for (int layer = 0; layer < 10; layer++) {
                                if (ti.tilemapWallTops.GetTile(x, y + 1, layer) != -1) ti.tilemapWallTops.SetTile(x, y + 1, layer, -1);
                            }
                        }
                        if (ti.tilemapShadows != null)
                        {
                            if (x + 1 < 160 && ti.tilemapShadows.GetTile(x + 1, y, 0) != -1) ti.tilemapShadows.SetTile(x + 1, y, 0, -1);
                            if(y + 1 < 160 && ti.tilemapShadows.GetTile(x, y + 1, 0) != -1) ti.tilemapShadows.SetTile(x, y + 1, 0, -1);
                            if (x + 1 < 160 && y + 1 < 160 && ti.tilemapShadows.GetTile(x + 1, y + 1, 0) != -1) ti.tilemapShadows.SetTile(x + 1, y + 1, 0, -1);
                        }
                        if(td.wallCollider != null && td.wallCollider.gameObject != null) wallObjects.Add(td.wallCollider.gameObject);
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
            for (int x = n - 1; x <= n1 + 1; x++)
            {
                for (int y = n2 - 1; y <= num + 1; y++)
                {
                    if (x > n - 1 && x < n1 + 1 && y > n2 - 1 && y < num + 1) continue;
                    TileData td = ti.tileArray[x, y];
                    if(td == null) continue;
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
                        if (x >= n - 1 && x <= n1 + 1 && y >= n2 - 1 && y <= num + 1) continue;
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
            if (outsideRebuilt > 0) logh("DEBUGROOM", "carve rebuilt outside wall tiles sharing deactivated merged colliders count=" + outsideRebuilt);
            for (int x = n; x <= n1; x++)
            {
                try { ti.SetupFloorTile(x, n2, 0); } catch { }
                try { ti.SetupFloorTile(x, num, 0); } catch { }
            }
            for (int y = n2; y <= num; y++) {
                try { ti.SetupFloorTile(n, y, 0); } catch { }
                try { ti.SetupFloorTile(n1, y, 0); } catch { }
            }
            if(ti.tilemapFloors != null) ti.tilemapFloors.Build();
            if (overlayCleared > 0)
            {
                if(ti.tilemapFloors2 != null) ti.tilemapFloors2.Build();
                if (ti.tilemapFloors3 != null) ti.tilemapFloors3.Build();
                if (ti.tilemapFloors4 != null) ti.tilemapFloors4.Build();
            }
            if (ti.tilemapWalls != null) ti.tilemapWalls.Build();
            if(ti.tilemapWallTops != null) ti.tilemapWallTops.Build();
            if(ti.tilemapShadows != null) ti.tilemapShadows.Build();
            ti.DirtyWalls();
            logh("DEBUGROOM", "carve done interior=" + n + ".." + n1 + "," + n2 + ".." + num + " wallsCleared=" + wallsCleared + " specialSkipped=" + specialSkipped + " floorsLaid=" + floorsLaid + " overlayCleared=" + overlayCleared + " wallObjectsOff=" + wallObjectsOff + " borderBuilt=" + borderBuilt + " borderExisting=" + borderExisting + " borderOpeningsSealed=" + borderOpenings + " borderRebuilt=" + borderRebuilt + " elapsedMs=" + (int)((Time.realtimeSinceStartup - f1) * 1000f));
            bool tmp17 = true;
            return tmp17;
        }


        private Vector3 test2(GameController gc, Vector3 playerPos)
        {
            Vector3 best = playerPos;
            int n = int.MaxValue;
            float f1 = float.MaxValue;
            for (float cx = 19.2f; cx <= 83.2f; cx += 6.4f)
            {
                for (float cy = 12.8f; cy <= 57.6f; cy += 6.4f)
                {
                    int n1 = 0;
                    if (gc.objectRealList != null)
                    {
                        foreach (ObjectReal obj in gc.objectRealList)
                        {
                            if (obj == null || obj.destroyed || obj.tr == null) continue;
                            Vector3 p = obj.tr.position;
                            if(p.x < cx - 19.2f || p.x > cx + 19.2f || p.y < cy - 9.6f || p.y > cy + 41.6f) continue;
                            string low = (obj.objectName ?? "").ToLowerInvariant();
                            n1 += (low == "wall" || low == "floor") ? 1 : 4;
                        }
                    }
                    if (gc.agentList != null)
                    {
                        foreach (Agent a in gc.agentList)
                        {
                            if (a == null || a.dead || a.isPlayer != 0 || a.tr == null) continue;
                            Vector3 p = a.tr.position;
                            if (p.x >= cx - 19.2f && p.x <= cx + 19.2f && p.y >= cy - 9.6f && p.y <= cy + 41.6f) n1 += 8;
                        }
                    }
                    float dist = Vector2.Distance(playerPos, new Vector2(cx, cy));
                    if (n1 < n || (n1 == n && dist < f1))
                    {
                        n = n1;
                        f1 = dist;
                        best = new Vector3(cx, cy, 0f);
                    }
                }
            }
            logh("DEBUGROOM", "origin chosen=" + best + " overlapScore=" + n + " playerPos=" + playerPos + " footprint=x+-19.2 y-9.6..+41.6");
            var tmp18 = best;
            return tmp18;
        }

        private static string dbglvl(GameController gc)
        {
            if (gc == null || gc.sessionDataBig == null) return gc != null ? (gc.levelType ?? "") : "";
            return gc.sessionDataBig.curLevelActual + "|" + gc.sessionDataBig.curLevel + "|" + gc.sessionDataBig.curLevelEndless + "|" + (gc.levelType ?? "");
        }

        private static void dbgcont(ObjectReal container, string kind, string[] poolNames, int[] poolMin, int[] poolMax)
        {
            if (container == null || container.objectInvDatabase == null)
            {
                logh("DEBUGROOM", kind + " fill skipped, " + kind + " or objectInvDatabase null");
                return;
            }
            int pick = rng1.Next(poolNames.Length);
            string s = poolNames[pick];
            int n = poolMin[pick] >= poolMax[pick] ? poolMin[pick] : rng1.Next(poolMin[pick], poolMax[pick] + 1);
            InvItem added = container.objectInvDatabase.AddItem(s, n);
            if (added == null)
            {
                logh("DEBUGROOM", kind + " fill FAILED AddItem returned null item=" + s + " count=" + n + " " + kind + "=" + idmini.Label(container.objectName, container.GetInstanceID()));
                return;
            }
            logh("DEBUGROOM", kind + " filled " + kind + "=" + idmini.Label(container.objectName, container.GetInstanceID()) + " item=" + s + " count=" + n);
        }

        private static void dbgchest(ObjectReal chest)
        {
            string[] poolNames = { "Pistol", "Shotgun", "Revolver", "Knife", "BaseballBat", "Crowbar", "Sword", "Axe", "Taser", "Grenade", "Fud", "HamSandwich", "BaconCheeseburger", "Banana", "Beer", "Whiskey", "Cocktail", "FirstAidKit", "BloodBag", "Antidote", "Lockpick", "Key", "SafeCombination", "HackingTool", "Wrench", "Handcuffs", "Cigarettes", "Laptop", "HardDrive", "CircuitBoard", "SignedBaseball", "Cologne", "Money" };
            int[] poolMin = { 8, 4, 4, 40, 40, 40, 40, 40, 1, 1, 2, 1, 1, 2, 1, 1, 1, 1, 1, 1, 2, 1, 1, 1, 40, 1, 1, 1, 1, 1, 1, 1, 20 };
            int[] poolMax = { 24, 10, 10, 100, 100, 100, 100, 100, 1, 3, 5, 3, 2, 5, 4, 1, 1, 1, 1, 1, 5, 1, 1, 1, 100, 1, 3, 1, 1, 3, 1, 1, 80 };
            dbgcont(chest, "chest", poolNames, poolMin, poolMax);
        }

        private static void dbgtrash(ObjectReal trash)
        {
            string[] poolNames = { "Fud", "HotFud", "Banana", "BananaPeel", "HamSandwich", "BaconCheeseburger", "Beer", "Cigarettes", "CigaretteLighter", "Rag", "Rock", "CardboardBox", "Tooth", "Money" };
            int[] poolMin = { 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1 };
            int[] poolMax = { 3, 2, 3, 2, 1, 1, 2, 3, 1, 1, 2, 1, 1, 15 };
            dbgcont(trash, "trash", poolNames, poolMin, poolMax);
        }

        private static int dbgchunk(GameController gc)
        {
            int n = 900000;
            try
            {
                if (gc != null && gc.loadLevel != null && gc.loadLevel.levelChunks != null)
                {
                    foreach (Chunk chunk in gc.loadLevel.levelChunks)
                    {
                        if (chunk != null && chunk.chunkID > n) n = chunk.chunkID;
                    }
                }
            }
            catch { }
            return n + 100;
        }

        private static void dbgdoor(GameController gc, Door door, bool shell)
        {
            if (door == null) return;
            int n = dbgchunk(gc);
            int n1 = 990001;
            Vector3 pos = door.tr.position;
            door.startingChunk = n;
            door.startingSector = 0;
            door.owner = n1;
            door.extraVar = 8;
            Vector3 helperPos = new Vector3(pos.x, pos.y + 0.64f, pos.z);
            Vector3 helper2Pos = new Vector3(pos.x, pos.y + 0.26f, pos.z);
            door.SpawnActions(helperPos, helper2Pos, n1, n, "N", 8, door.objectCollider != null ? door.objectCollider : door.GetComponent<BoxCollider2D>(), null);
            door.canComeIn = false;
            door.noEntryCleared = false;
            door.immediateInteractions = false;
            if (!shell && door.doorHelper != null) door.doorHelper.tr.position = new Vector3(pos.x, pos.y + 6.4f, pos.z);
            if (!door.locked) door.Lock();
            logh("DEBUGROOM", "door setup " + idmini.Label(door.objectName, door.GetInstanceID()) + " shell=" + shell + " locked=" + door.locked + " owner=" + door.owner + " chunk=" + door.startingChunk + " canComeIn=" + door.canComeIn + " noEntryCleared=" + door.noEntryCleared + " dir=" + door.direction + " helperPos=" + (door.doorHelper != null ? door.doorHelper.tr.position.ToString() : "null"));
        }

        public void test1()
        {
            try
            {
                GameController gc = GameController.gameController;
                if (gc == null || gc.playerAgent == null || gc.spawnerMain == null)
                {
                    logh("DEBUGROOM", "abort gc/player/spawner null");
                    statline = "Debug room: no player yet.";
                    return;
                }
                if (!gc.serverPlayer)
                {
                    logh("DEBUGROOM", "abort not serverPlayer, single player only");
                    statline = "Debug room: single player only.";
                    return;
                }
                Agent player = gc.playerAgent;
                bool ok1 = false;
                if (gc.agentList != null)
                {
                    foreach (Agent candidate in gc.agentList)
                    {
                        string s;
                        if (candidate != null && DebugRoomAgents.TryGetValue(candidate.agentID, out s) && candidate.agentName == s) { ok1 = true; break; }
                    }
                }
                if(dbgon && ok1 && dbglvl2 == dbglvl(gc))
                {
                    player.movement.Teleport(new Vector3(dbgpos.x, dbgpos.y - 1.6f, 0f));
                    logh("DEBUGROOM", "teleported player back to room origin=" + dbgpos + " frozen=" + DebugRoomFrozen.Count);
                    statline = "Debug room.";
                    return;
                }
                DebugRoomFrozen.Clear();
                DebugRoomAgents.Clear();
                Vector3 origin;
                int n;
                int n1;
                string s1;
                if (pickcarve(gc, player.tr.position, out n, out n1, out s1))
                {
                    origin = new Vector3(n * 0.64f, n1 * 0.64f, 0f);
                    try { dbgroom(gc, n, n1); }
                    catch (Exception ex) { LogError("DEBUGROOM", ex, "CarveDebugRoom partial, spawning at carve origin anyway"); }
                }
                else
                {
                    logh("DEBUGROOM", "carve fallback reason=" + s1 + " using legacy origin");
                    origin = test2(gc, player.tr.position);
                }
                dbgpos = origin;
                dbglvl2 = dbglvl(gc);
                string[] objectTypes = { "Door", "Safe", "ChestBasic", "TrashCan", "SwitchBasic", "Television", "Shelf", "SecurityCam" };
                string[] classTypes = { "Cop", "Thief", "Bartender", "Shopkeeper", "Doctor", "Hacker", "Gangbanger", "Hobo", "Scientist", "UpperCruster" };
                List<ObjectReal> spawnedObjects = new List<ObjectReal>();
                List<Agent> spawnedAgents = new List<Agent>();
                int objectOk = 0;
                int agentOk = 0;
                for (int col = 0; col < objectTypes.Length; col++) {
                    for (int row = 0; row < 3; row++)
                    {
                        Vector3 pos = new Vector3(origin.x + (col - 3.5f) * 3.2f, origin.y + 4.8f + row * 3.2f, 0f);
                        try
                        {
                            ObjectReal obj = gc.spawnerMain.spawnObjectReal(pos, null, objectTypes[col]);
                            if (obj == null) { logh("DEBUGROOM", "object spawn null type=" + objectTypes[col] + " pos=" + pos); continue; }
                            Door door = obj as Door;
                            if (door != null) dbgdoor(gc, door, false);
                            Safe safe = obj as Safe;
                            if (safe != null) { safe.startingChunk = dbgchunk(gc); safe.locked = true; }
                            spawnedObjects.Add(obj);
                            objectOk++;
                            logh("DEBUGROOM", "object " + idmini.Label(obj.objectName, obj.GetInstanceID()) + " pos=" + obj.tr.position + " chunk=" + obj.startingChunk + " locked=" + ((door != null && door.locked) || (safe != null && safe.locked)));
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
                            if (npc == null) { logh("DEBUGROOM", "agent spawn null type=" + classTypes[col] + " pos=" + pos); continue; }
                            DebugRoomFrozen[npc.agentID] = npc.agentName;
                            DebugRoomAgents[npc.agentID] = npc.agentName;
                            dbgfreeze(npc);
                            spawnedAgents.Add(npc);
                            agentOk++;
                            logh("DEBUGROOM", "agent " + npc.agentName + " (" + npc.agentName + " #" + idmini.For(npc.agentName, npc.agentID) + ") id=" + npc.agentID + " pos=" + npc.tr.position);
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
                    try {
                        int wallOk = 0;
                        for (int t = -5; t <= 5; t++) {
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
                        if(bDoor != null)
                        {
                            Door bd = bDoor as Door;
                            if (bd != null) dbgdoor(gc, bd, true);
                            spawnedObjects.Add(bDoor);
                        }
                        ObjectReal bObj = gc.spawnerMain.spawnObjectReal(new Vector3(bx - 1.6f, by + 1.6f, 0f), null, buildingObjects[b]);
                        if (bObj != null) spawnedObjects.Add(bObj);
                        Agent bNpc = gc.spawnerMain.SpawnAgent(new Vector3(bx + 1.6f, by, 0f), null, buildingNpcs[b]);
                        if (bNpc != null)
                        {
                            DebugRoomFrozen[bNpc.agentID] = bNpc.agentName;
                            DebugRoomAgents[bNpc.agentID] = bNpc.agentName;
                            dbgfreeze(bNpc);
                            spawnedAgents.Add(bNpc);
                            agentOk++;
                        }
                        buildingOk++;
                        logh("DEBUGROOM", "building " + buildingTypes[b] + " shell center=" + bx + "," + by + " walls=" + wallOk + "/43 door=" + (bDoor != null ? idmini.Label(bDoor.objectName, bDoor.GetInstanceID()) : "null") + " interior=" + buildingObjects[b] + " npc=" + buildingNpcs[b]);
                    }
                    catch (Exception ex) { LogError("DEBUGROOM", ex, "spawn building " + buildingTypes[b]); }
                }
                dbgon = true;
                player.movement.Teleport(new Vector3(origin.x, origin.y - 1.6f, 0f));
                StartCoroutine(dbgkeys(spawnedAgents, spawnedObjects));
                logh("DEBUGROOM", "spawned objects=" + objectOk + "/24 agents=" + agentOk + "/32 buildings=" + buildingOk + "/12 spacing=3.2 origin=" + origin + " level=" + dbglvl2);
                statline = "Debug room: " + objectOk + " objects, " + agentOk + " NPCs, " + buildingOk + " buildings. F9 returns here.";
            }
            catch (Exception ex) { LogError("DEBUGROOM", ex, "SpawnDebugRoom"); }
        }


        private static void dbgsafe(ObjectReal safe)
        {
            string[] poolNames = { "Money", "SignedBaseball", "Cologne", "Laptop", "HardDrive", "CircuitBoard", "Grenade", "FirstAidKit" };
            int[] poolMin = { 40, 1, 1, 1, 1, 1, 1, 1 };
            int[] poolMax = { 150, 1, 1, 1, 1, 2, 2, 1 };
            dbgcont(safe, "safe", poolNames, poolMin, poolMax);
        }


        private IEnumerator dbgkeys(List<Agent> agents, List<ObjectReal> objects)
        {
            GameController keysGc = GameController.gameController;
            string s = keysGc != null ? dbglvl(keysGc) : "";
            yield return new WaitForSeconds(1f);
            GameController keysGcAfter = GameController.gameController;
            string s1 = keysGcAfter != null ? dbglvl(keysGcAfter) : "";
            if (s != s1)
            {
                logh("DEBUGROOM", "keys/fill aborted, floor changed during wait " + s + " -> " + s1);
                yield break;
            }
            foreach (ObjectReal container in objects)
            {
                try
                {
                    if (container == null || container.destroyed) continue;
                    if (container is ChestBasic) dbgchest(container);
                    else if (container is TrashCan) dbgtrash(container);
                    else if (container is Safe) dbgsafe(container);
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
                    if (invtot(npc) == 0) npc.inventory.FillAgent();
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
                        if(combo != null)
                        {
                            combo.specificChunk = chunk;
                            if (!combo.chunks.Contains(chunk)) combo.chunks.Add(chunk);
                        }
                    }
                    if (DebugRoomFrozen.ContainsKey(npc.agentID)) dbgfreeze(npc);
                    logh("DEBUGROOM", "keys given npc=" + npc.agentName + "/" + npc.agentID + " doorChunks=[" + string.Join(",", doorChunks.ConvertAll(c => c.ToString()).ToArray()) + "] safeChunks=[" + string.Join(",", safeChunks.ConvertAll(c => c.ToString()).ToArray()) + "] inventory{" + invinfo(npc) + "}");
                }
                catch (Exception ex) { LogError("DEBUGROOM", ex, "DebugRoomKeys " + (npc != null ? npc.agentName : "null")); }
            }
        }


        public void chatopen(Agent agent)
        {
            logh("CHAT", "OpenChat begin previousChat=" + npcstate(chatnpc) + " newAgent=" + npcstate(agent) + " receiveEnabledBefore=" + rcvon + " receiveAgentId=" + rcvid);
            if (rcvon && agent != null && rcvid != agent.agentID) { rcvon = false; rcvid = -1; rcvamt = 0; }
            chatnpc = agent;
            agent.tempDontMove = true;
            chatsheet1 = getsheet1(agent);
            agent.agentRealName = chatsheet1.ClassName + " (" + chatsheet1.Name + " " + (chatsheet1.Gender == "female" ? "\u2640" : "\u2642") + ")";
            if (chatsheet1.Gender == "female" && agent.agentHitboxScript != null)
            {
                agent.agentHitboxScript.facialHairType = "None";
                if (agent.agentHitboxScript.facialHair != null) agent.agentHitboxScript.facialHair.gameObject.SetActive(false);
                if (agent.agentHitboxScript.facialHairWB != null) agent.agentHitboxScript.facialHairWB.gameObject.SetActive(false);
            }
            inptext = "";
            iswait = false;
            statline = "";
            Agent player = GameController.gameController.playerAgent;
            plrhp0 = player != null ? player.health : 100f;
            if (player != null && player.agentHitboxScript != null && !string.IsNullOrEmpty(player.agentHitboxScript.facialHairType) && player.agentHitboxScript.facialHairType != "None")
            {
                sesgender = "male";
            }
            else if (plrgender.Value == "male" || plrgender.Value == "female")
            {
                sesgender = plrgender.Value;
            }
            else
            {
                sesgender = "male";
            }
            logh("CHAT", "OpenChat done sheet{" + npcinfo(chatsheet1) + "} playerGender=" + sesgender + " playerHealthAtOpen=" + F(plrhp0) + " npc=" + npcstate(chatnpc) + " player=" + npcstate(player));
            lognear("CHAT-OPEN", chatnpc);
            sayplr();
        }


        public void sayplr()
        {
            try
            {
                Agent player = GameController.gameController.playerAgent;
                if (player != null) player.Say(inptext.Length > 0 ? inptext : " ");
            }
            catch (Exception ex) { LogWarning("ShowPlayerBox failed: " + ex.Message); LogError("CHAT", ex, "ShowPlayerBox"); }
        }

        public void chatbye(string reason = "unspecified")
        {
            logh("CHAT", "CloseChat reason=" + Esc(reason) + " waiting=" + iswait + " input=" + Esc(inptext) + " receiveEnabledBefore=" + rcvon + " receiveAgentId=" + rcvid + " sheet{" + npcinfo(chatsheet1) + "} npc=" + npcstate(chatnpc));
            Agent closingAgent = chatnpc;
            if(closingAgent != null)
            {
                closingAgent.tempDontMove = DebugRoomFrozen.ContainsKey(closingAgent.agentID);
                Agent closingPlayer = GameController.gameController != null ? GameController.gameController.playerAgent : null;
                if (closingPlayer != null && (closingAgent.interactingAgent == closingPlayer || closingAgent.interactingAgent == null))
                {
                    closingAgent.interactingAgent = null;
                    closingAgent.someoneInteracting = false;
                    logh("CHAT", "CloseChat cleared stale interactingAgent npc=" + closingAgent.agentName + "/" + closingAgent.agentID);
                }
            }
            chatnpc = null;
            chatsheet1 = null;
            iswait = false;
            showlog1 = false;
            try
            {
                GameController gc = GameController.gameController;
                if (gc != null && gc.playerAgent != null) gc.playerAgent.Say("");
            }
            catch (Exception ex) { LogError("CHAT", ex, "CloseChat clearing player bubble"); }
            logh("CHAT", "CloseChat done receiveEnabled=" + rcvon + " receiveAgentId=" + rcvid);
            if (reason != "GiveItem pressed") StartCoroutine(fixinteract(closingAgent));
        }


        private IEnumerator fixinteract(Agent closingAgent)
        {
            yield return null;
            yield return null;
            try
            {
                Agent player = GameController.gameController != null ? GameController.gameController.playerAgent : null;
                if (player != null && player.interactionHelper != null && chatnpc == null && player.interactingAgent == null && !player.interactionHelper.clientInteracting)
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
                    logh("CHAT", "interaction refresh restored after close npc=" + (closingAgent != null ? closingAgent.agentName + "/" + closingAgent.agentID : "none") + " triggerCount=" + player.interactionHelper.TriggerList.Count);
                }
            }
            catch (Exception ex) { LogError("CHAT", ex, "RestoreInteractionAfterChat"); }
        }

        public static npc1 getsheet1(Agent agent)
        {
            npc1 sheet;
            int n = agent.GetInstanceID();
            if (Sheets.TryGetValue(n, out sheet))
            {
                if (sheet.ClassName == agent.agentName)
                {
                    var tmp19 = sheet;
                    return tmp19;
                }
                logh("SHEET", "cache class mismatch agentId=" + agent.agentID + " cachedClass=" + sheet.ClassName + " agentClass=" + agent.agentName + " cached{" + npcinfo(sheet) + "} agent=" + npcstate(agent));
                Sheets.Remove(n);
            }
            npc1 loaded = loadnpc(agent);
            sheet = loaded ?? fuck.Generate(agent);
            Sheets[n] = sheet;
            if (loaded != null && fuck.fixvoice(sheet)) { try { savenpcs(); } catch { } }
            logh("SHEET", "created source=" + (loaded != null ? "disk" : "generated") + " sheet{" + npcinfo(sheet) + "} agent=" + npcstate(agent) + " cachedSheets=" + Sheets.Count);
            var tmp20 = sheet;
            return tmp20;
        }

        private static string npcpath()
        {
            return System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "SorLlmNpc-sheets.txt");
        }


        public static void logtsk(string verb, bool ok, string reason)
        {
            try
            {
                Instance.LogInfo("Task verb=" + verb + " ok=" + ok + " reason=" + reason);
            }
            catch { }
        }


        public static bool verbon()
        {
            return verblog == null || verblog.Value;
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

        public static void logh(string category, string message)
        {
            if (!verbon() || Instance == null) return;
            try { Instance.Logger.LogInfo("[HYPER t=" + F(Time.time) + " frame=" + Time.frameCount + " " + category + "] " + message); }
            catch { }
        }

        public static void loghb(string category, string title, string body)
        {
            if (!verbon() || Instance == null) return;
            try
            {
                string s = body ?? "<null>";
                Instance.Logger.LogInfo("[HYPER t=" + F(Time.time) + " frame=" + Time.frameCount + " " + category + "] BEGIN " + title + " chars=" + s.Length + " lines=" + s.Split('\n').Length + "\n" + s + "\n[HYPER " + category + "] END " + title);
            }
            catch { }
        }

        public static void LogError(string category, Exception ex, string context)
        {
            if (Instance == null) return;
            try { Instance.Logger.LogWarning("[HYPER-ERROR t=" + F(Time.time) + " frame=" + Time.frameCount + " " + category + "] context=" + Esc(context) + " exception=" + (ex != null ? ex.ToString() : "<null>")); }
            catch { }
        }

        public static bool durachk(InvItem item)
        {
            return item != null && (item.isWeapon || item.weaponCode != weaponType.None || item.isArmor || item.isArmorHead || item.hasCharges || item.rechargeAmount != 0 || !string.IsNullOrEmpty(item.armorDepletionType) || !item.stackable);
        }

        public static string cntlbl(InvItem item)
        {
            if (item == null) return "";
            return durachk(item) ? item.invItemName : item.invItemName + " x" + item.invItemCount;
        }

        public static string invinfo(Agent agent)
        {
            if (agent == null) return "<null agent>";
            try
            {
                List<string> parts = new List<string>();
                int n = 0;
                foreach (InvItem item in agent.inventory.InvItemList)
            {
                if (item == null || string.IsNullOrEmpty(item.invItemName) || item.invItemCount <= 0) continue;
                parts.Add(cntlbl(item));
                    n += durachk(item) ? 1 : item.invItemCount;
                }
                string s = agent.inventory.equippedWeapon != null ? agent.inventory.equippedWeapon.invItemName : "none";
                return "total=" + n + " weapon=" + s + " items=[" + string.Join(", ", parts.ToArray()) + "]";
            }
            catch (Exception ex) { return "<inventory error " + ex.Message + ">"; }
        }

        public static string goalsinfo(Agent agent)
        {
            if (agent == null || agent.brain == null || agent.brain.Goals == null) return "<no brain/goals>";
            try
            {
                List<string> parts = new List<string>();
                foreach (Goal goal in agent.brain.Goals) parts.Add(goalinfo(goal, 0));
                return "count=" + parts.Count + " [" + string.Join(" | ", parts.ToArray()) + "]";
            }
            catch (Exception ex) { return "<goals error " + ex.Message + ">"; }
        }

        private static string goalinfo(Goal goal, int depth)
        {
            if (goal == null) return "<null goal>";
            string text = goal.GetType().Name + "(name=" + goal.goalName + " code=" + goal.goalCode + " state=" + goal.goalState + "/" + goal.goalStateCode + " base=" + goal.baseGoal;
            if (depth < 3 && goal.SubGoals != null && goal.SubGoals.Count > 0)
            {
                List<string> subs = new List<string>();
                foreach (Goal sub in goal.SubGoals) subs.Add(goalinfo(sub, depth + 1));
                text += " subs=[" + string.Join(" | ", subs.ToArray()) + "]";
            }
            return text + ")";
        }

        public static string objinfo(ObjectReal obj)
        {
            if (obj == null) return "<null object>";
            try
            {
                string s = "";
                Door door = obj as Door;
                if (door != null) s = " locked=" + door.locked + " noEntryCleared=" + door.noEntryCleared + " canComeIn=" + door.canComeIn;
                return obj.objectName + " (" + obj.GetInstanceID() + ") pos=" + obj.tr.position + " destroyed=" + obj.destroyed + " active=" + obj.gameObject.activeInHierarchy + " owner=" + obj.owner + " objectAgent=" + (obj.objectAgent != null ? obj.objectAgent.agentName + "/" + obj.objectAgent.agentID : "none") + s;
            }
            catch (Exception ex) { return "<object error " + ex.Message + ">"; }
        }

        public static string iteminfo(Item item)
        {
            if (item == null) return "<null item>";
            try
            {
                return (item.invItem != null ? item.invItem.invItemName + " x" + item.invItem.invItemCount : "<no invItem>") + " (" + item.GetInstanceID() + ") pos=" + item.tr.position + " active=" + item.gameObject.activeInHierarchy;
            }
            catch (Exception ex) { return "<item error " + ex.Message + ">"; }
        }

        public static string npcstate(Agent agent)
        {
            if (agent == null) return "<null agent>";
            try
            {
                Agent player = GameController.gameController != null ? GameController.gameController.playerAgent : null;
                string s = "n/a";
                if (player != null && agent != player)
                {
                    try { s = agent.relationships.GetRel(player); } catch (Exception ex) { s = "<rel error " + ex.Message + ">"; }
                }
                float f1 = player != null && agent.tr != null && player.tr != null ? Vector2.Distance(agent.tr.position, player.tr.position) : -1f;
                return "id=" + agent.agentID + " class=" + agent.agentName + " realName=" + Esc(agent.agentRealName) + " isPlayer=" + agent.isPlayer + " dead=" + agent.dead + " health=" + F(agent.health) + "/" + F(agent.healthMax) + " pos=" + agent.tr.position + " distToPlayer=" + F(f1) + " relToPlayer=" + s + " job=" + Esc(agent.job) + " jobCode=" + agent.jobCode + " jobBig=" + Esc(agent.jobBig) + " defaultGoal=" + Esc(agent.defaultGoal) + " previousDefaultGoal=" + Esc(agent.previousDefaultGoal) + " agentActive=" + agent.agentActive + " tempDontMove=" + agent.tempDontMove + " assignedPos=" + agent.assignedPos + " assignedObject=" + objinfo(agent.assignedObject) + " assignedAgent=" + (agent.assignedAgent != null ? agent.assignedAgent.agentName + "/" + agent.assignedAgent.agentID : "none") + " opponent=" + (agent.opponent != null ? agent.opponent.agentName + "/" + agent.opponent.agentID + " dead=" + agent.opponent.dead : "none") + " opponentID=" + agent.opponentID + " goGettingTarget=" + iteminfo(agent.goGettingTarget) + " ownerID=" + agent.ownerID + " slaveOwners=" + (agent.slaveOwners != null ? agent.slaveOwners.Count : -1) + " slavesOwned=" + (agent.slavesOwned != null ? agent.slavesOwned.Count : -1) + " enslavedByPlayer=" + agent.enslavedByPlayer + " inventory{" + invinfo(agent) + "} goals{" + goalsinfo(agent) + "}";
            }
            catch (Exception ex) { return "<agent state error " + ex.ToString() + ">"; }
        }

        public static string npcinfo(npc1 sheet)
        {
            if (sheet == null) return "<null sheet>";
            return "agentId=" + sheet.AgentId + " class=" + sheet.ClassName + " name=" + sheet.Name + " gender=" + sheet.Gender + " traits=[" + string.Join(", ", sheet.Traits.ToArray()) + "] likes=[" + string.Join(", ", sheet.Likes.ToArray()) + "] dislikes=[" + string.Join(", ", sheet.Dislikes.ToArray()) + "] stubbornness=" + sheet.Charisma + " morals=" + sheet.Morals + " rel=" + sheet.Rel + " relTag=" + reltag(sheet.Rel) + " failCount=" + sheet.FailCount + " historyCount=" + sheet.History.Count;
        }

        public static string parsestate(replydata parsed)
        {
            if (parsed == null) return "<null parsed>";
            return "reply=" + Esc(parsed.Reply) + " verb=" + Esc(parsed.Verb) + " target=" + Esc(parsed.Target) + " amount=" + parsed.Amount + " amountRaw=" + parsed.AmountRaw + " amountSet=" + parsed.AmountSet + " relChange=" + parsed.RelChange;
        }

        public static void lognear(string category, Agent npc)
        {
            if (!verbon() || npc == null) return;
            try
            {
                GameController gc = GameController.gameController;
                List<KeyValuePair<float, string>> people = new List<KeyValuePair<float, string>>();
                int n = 0;
                foreach (Agent other in gc.agentList)
                {
                    n++;
                    if (other == null || other == npc) continue;
                    float dist = Vector2.Distance(npc.tr.position, other.tr.position);
                    if (dist > 25f) continue;
                    people.Add(new KeyValuePair<float, string>(dist, other.agentName + " (" + Esc(other.agentRealName) + ") id=" + other.agentID + " isPlayer=" + other.isPlayer + " dead=" + other.dead + " health=" + F(other.health) + " job=" + Esc(other.job) + " pos=" + other.tr.position + " dist=" + F(dist)));
                }
                people.Sort((a, b) => a.Key.CompareTo(b.Key));
                List<string> peopleParts = new List<string>();
                for (int i = 0; i < people.Count && i < 40; i++) peopleParts.Add(people[i].Value);
                logh(category, "NEARBY-PEOPLE scanned=" + n + " within25m=" + people.Count + " shown=" + peopleParts.Count + " [" + string.Join(" | ", peopleParts.ToArray()) + "]");

                List<KeyValuePair<float, string>> objects = new List<KeyValuePair<float, string>>();
                int n1 = 0;
                int n2 = 0;
                foreach (ObjectReal obj in gc.objectRealList)
                {
                    n1++;
                    if (obj == null || string.IsNullOrEmpty(obj.objectName)) { n2++; continue; }
                    string low = obj.objectName.ToLowerInvariant();
                    if (low == "wall" || low == "floor") { n2++; continue; }
                    float dist = Vector2.Distance(npc.tr.position, obj.tr.position);
                    if (dist > 25f) continue;
                    objects.Add(new KeyValuePair<float, string>(dist, objinfo(obj) + " dist=" + F(dist)));
                }
                objects.Sort((a, b) => a.Key.CompareTo(b.Key));
                List<string> objectParts = new List<string>();
                for (int i = 0; i < objects.Count && i < 60; i++) objectParts.Add(objects[i].Value);
                logh(category, "NEARBY-OBJECTS scanned=" + n1 + " excluded=" + n2 + " within25m=" + objects.Count + " shown=" + objectParts.Count + " [" + string.Join(" | ", objectParts.ToArray()) + "]");

                List<KeyValuePair<float, string>> floor = new List<KeyValuePair<float, string>>();
                int num = 0;
                foreach (Item item in gc.itemList)
                {
                    num++;
                    if (item == null || item.invItem == null) continue;
                    float dist = Vector2.Distance(npc.tr.position, item.tr.position);
                    if (dist > 25f) continue;
                    floor.Add(new KeyValuePair<float, string>(dist, iteminfo(item) + " dist=" + F(dist)));
                }
                floor.Sort((a, b) => a.Key.CompareTo(b.Key));
                List<string> floorParts = new List<string>();
                for (int i = 0; i < floor.Count && i < 40; i++) floorParts.Add(floor[i].Value);
                logh(category, "NEARBY-FLOOR scanned=" + num + " within25m=" + floor.Count + " shown=" + floorParts.Count + " [" + string.Join(" | ", floorParts.ToArray()) + "]");
            }
            catch (Exception ex) { LogError(category, ex, "nearby snapshot"); }
        }

        public static void savenpcs()
        {
            try
            {
                List<string> lines = new List<string>();
                try
                {
                    string s = npcpath();
                    if (System.IO.File.Exists(s))
                    {
                        bool ok1 = false;
                        foreach (string existingLine in System.IO.File.ReadAllLines(s))
                        {
                            if (existingLine.StartsWith("SHEET|"))
                            {
                                string[] ep = existingLine.Split('|');
                                ok1 = ep.Length >= 3;
                                if (ok1)
                                {
                                    foreach (npc1 mem in Sheets.Values)
                                    {
                                        if (mem.ClassName == ep[1] && mem.Name == ep[2]) { ok1 = false; break; }
                                    }
                                }
                            }
                            if (ok1) lines.Add(existingLine);
                        }
                    }
                }
                catch (Exception ex) { LogError("SHEET", ex, "SaveSheets preserving disk sheets"); }
                foreach (npc1 sh in Sheets.Values)
                {
                    lines.Add("SHEET|" + sh.ClassName + "|" + sh.Name + "|" + sh.Gender + "|" + string.Join(",", sh.Traits.ToArray()) + "|" + string.Join(",", sh.Likes.ToArray()) + "|" + string.Join(",", sh.Dislikes.ToArray()) + "|" + sh.Charisma + "|" + sh.Morals + "|" + sh.Rel + "|" + (sh.Voice ?? "").Replace("\r", " ").Replace("|", "/") + "|" + (sh.Hook ?? "").Replace("\r", " ").Replace("|", "/"));
                    foreach (string h in sh.History) lines.Add("HIST|" + h.Replace("\n", " ").Replace("\r", " ").Replace("|", "/"));
                }
                System.IO.File.WriteAllLines(npcpath(), lines.ToArray());
                logh("SHEET", "SaveSheets path=" + npcpath() + " sheets=" + Sheets.Count + " lines=" + lines.Count);
            }
            catch (Exception ex) { Instance.LogWarning("SaveSheets failed: " + ex.Message); LogError("SHEET", ex, "SaveSheets"); }
        }

        private static npc1 loadnpc(Agent agent)
        {
            try
            {
                string path = npcpath();
                if (!System.IO.File.Exists(path)) { logh("SHEET", "LoadSheet no file path=" + path + " agent=" + npcstate(agent)); return null; }
                npc1 current = null;
                npc1 found = null;
                foreach (string line in System.IO.File.ReadAllLines(path))
                {
                    if (line.StartsWith("SHEET|"))
                    {
                        string[] p = line.Split('|');
                        if (p.Length < 10) { current = null; continue; }
                        current = new npc1();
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
                logh("SHEET", "LoadSheet path=" + path + " found=" + (found != null) + " agentClass=" + agent.agentName + " agentRealName=" + Esc(agent.agentRealName) + (found != null ? " sheet{" + npcinfo(found) + "}" : ""));
                var tmp21 = found;
                return tmp21;
            }
            catch (Exception ex) { LogError("SHEET", ex, "LoadSheet"); return null; }
        }



        private void OnGUI()
        {

            if (showdbg == true)
            {
                dbgdraw();
            }
            if (showlog1 && (chatnpc == null || chatsheet1 == null))
            {
                List<string> all = new List<string>();
                foreach (npc1 sh in Sheets.Values)
                {
                    all.Add("== " + sh.ClassName + " (" + sh.Name + ") ==");
                    all.AddRange(sh.History);
                }
                logdraw("Global chat log - ' / F7 to hide", all);
                return;
            }
            if (chatnpc == null || chatsheet1 == null)
            {
                return;
            }
            if (showlog1 == true)
            {
                logdraw(chatsheet1.ClassName + " (" + chatsheet1.Name + " " + (chatsheet1.Gender == "female" ? "\u2640" : "\u2642") + ") - ' / F7 to hide", chatsheet1.History);
            }
        }

        private GUIStyle logstyle;
        private void logdraw(string title, List<string> lines)
        {
            float w = Mathf.Min(520f, Screen.width - 20f);
            float h = Mathf.Min(420f, Screen.height - 20f);
            float x = (Screen.width - w) / 2f;
            float y = (Screen.height - h) / 2f;
            Rect boxRect = new Rect(x, y, w, h);
            GUI.Box(boxRect, title);
            Rect scrollRect = new Rect(x + 10f, y + 28f, w - 20f, h - 40f);
            if (logstyle == null)
            {
                logstyle = new GUIStyle(GUI.skin.label);
                logstyle.fontSize = 16;
                logstyle.wordWrap = true;
                logstyle.richText = false;
            }
            GUIStyle logStyle = logstyle;
            float f1 = scrollRect.width - 24f;
            List<string> shown = lines.Count > 0 ? lines : new List<string> { "(no messages yet)" };
            List<float> heights = new List<float>(shown.Count);
            float f2 = 6f;
            foreach (string line in shown)
            {
                float t1 = Mathf.Max(22f, logStyle.CalcHeight(new GUIContent(line ?? ""), f1)) + 4f;
                heights.Add(t1);
                f2 += t1;
            }
            f2 = Mathf.Max(scrollRect.height, f2);
            if (Event.current.type == EventType.ScrollWheel && boxRect.Contains(Event.current.mousePosition))
            {
                scrpos.y += Event.current.delta.y * 30f;
                Event.current.Use();
            }
            scrpos.x = 0f;
            scrpos.y = Mathf.Clamp(scrpos.y, 0f, Mathf.Max(0f, f2 - scrollRect.height));
            scrpos = GUI.BeginScrollView(scrollRect, scrpos, new Rect(0f, 0f, scrollRect.width - 20f, f2), false, true);
            float t2 = 2f;
            for (int i = 0; i < shown.Count; i++)
            {
                GUI.Label(new Rect(0f, t2, f1, heights[i] - 4f), shown[i] ?? "", logStyle);
                t2 += heights[i];
            }
            GUI.EndScrollView();
        }

        private void dbgdraw()
        {
            float w = 560f;
            float h = 480f;
            GUI.Box(new Rect(10f, 10f, w, h), "SOR LLM NPC DEBUG (F8)");
            dbgscr = GUI.BeginScrollView(new Rect(20f, 40f, w - 20f, h - 60f), dbgscr, new Rect(0f, 0f, w - 40f, 1400f));
            float y = 0f;
            if (chatsheet1 != null)
            {
                GUI.Label(new Rect(0f, y, w - 44f, 120f),
                    "NPC: " + chatsheet1.ClassName + " (" + chatsheet1.Name + ") " + chatsheet1.Gender +
                    "\nTraits: " + string.Join(", ", chatsheet1.Traits.ToArray()) +
                    "\nLikes: " + string.Join(", ", chatsheet1.Likes.ToArray()) +
                    "\nDislikes: " + string.Join(", ", chatsheet1.Dislikes.ToArray()) +
                    "\nStubbornness: " + chatsheet1.Charisma + " Morals: " + chatsheet1.Morals + " (" + moraltag(chatsheet1.Morals) + ") Rel: " + chatsheet1.Rel +
                    "\nParse fails: " + chatsheet1.FailCount);
                y += 125f;
            }
            GUI.Label(new Rect(0f, y, w - 44f, 22f), "--- LAST PROMPT ---");
            y += 24f;
            GUI.Label(new Rect(0f, y, w - 44f, 600f), lastprmt);
            y += 610f;
            GUI.Label(new Rect(0f, y, w - 44f, 22f), "--- LAST RAW OUTPUT ---");
            y += 24f;
            GUI.Label(new Rect(0f, y, w - 44f, 300f), lastraw1);
            GUI.EndScrollView();
        }

        private static bool plrlogchk(string raw)
        {
            string t = (raw ?? "").Trim().ToLowerInvariant();
            return t == "!log" || (t.StartsWith("!log") && t.Length > 4 && !char.IsLetterOrDigit(t[4]));
        }

        public void SendMessage()
        {
            logh("SEND", "SendMessage called waiting=" + iswait + " chatAgentNull=" + (chatnpc == null) + " chatSheetNull=" + (chatsheet1 == null) + " rawInput=" + Esc(inptext));
            if ((iswait && !plrlogchk(inptext)) || chatnpc == null || chatsheet1 == null)
            {
                logh("SEND", "SendMessage rejected waiting/chat null");
                return;
            }
            string text = inptext.Trim();
            if (text.Length == 0)
            {
                logh("SEND", "SendMessage rejected empty after trim");
                return;
            }
            logh("SEND", "playerText=" + Esc(text) + " chars=" + text.Length + " debugBang=" + text.StartsWith("!") + " sheet{" + npcinfo(chatsheet1) + "} npc=" + npcstate(chatnpc));
            inptext = "";
            if (dbgmenu.Value && text.ToLowerInvariant() == "!debugroom")
            {
                logh("DEBUGROOM", "chat command received");
                chatbye("debugroom");
                test1();
                return;
            }
            if (dbgmenu.Value && (text.ToLowerInvariant().StartsWith("!exec ") || text.ToLowerInvariant().StartsWith("!debug ")))
            {
                string spec = text.Substring(text.IndexOf(' ') + 1).Trim();
                string[] parts = spec.Split(new char[] { ':' }, 2);
                replydata direct = new replydata();
                direct.Reply = "ok";
                direct.Verb = parts[0].Trim().ToLowerInvariant();
                direct.Target = parts.Length > 1 ? parts[1].Trim() : "none";
                direct.Amount = 1;
                string[] amtParts = direct.Target.Split(' ');
                int n;
                if (amtParts.Length > 1 && int.TryParse(amtParts[amtParts.Length - 1], out n)) { direct.Amount = n; direct.AmountRaw = n; direct.AmountSet = true; direct.Target = string.Join(" ", amtParts, 0, amtParts.Length - 1); }
                direct.RelChange = 0;
                logh("EXEC-DIRECT", "verb=" + direct.Verb + " target=" + Esc(direct.Target));
                inptext = "";
                Agent execAgent = chatnpc;
                npc1 execSheet = chatsheet1;
                chatbye("exec direct");
                int gen = QueueGenerations.ContainsKey(execAgent.agentID) ? QueueGenerations[execAgent.agentID] + 1 : 1;
                QueueGenerations[execAgent.agentID] = gen;
                StartCoroutine(runq(execAgent, execSheet, new List<replydata> { direct }, gen, 0, true));
                return;
            }
            if (dbgmenu.Value && text.ToLowerInvariant() == "debug")
            {
                logh("SEND", "debug command forcing parse fail path");
                badparse();
                return;
            }
            if (dbgmenu.Value && text.ToLowerInvariant() == "debugraw")
            {
                logh("SEND", "debugraw command opening F8 overlay");
                showdbg = true;
                statline = "Raw output in debug overlay (F8).";
                return;
            }
            if (plrlogchk(text))
            {
                string note = text.Substring(4).Trim().TrimStart(':', '-', ' ').Trim();
                logh("PLAYER-LOG", "note=" + Esc(note) + " npc=" + chatnpc.agentName + "/" + chatnpc.agentID + " sheet=" + chatsheet1.ClassName + "/" + chatsheet1.Name + " playerPos=" + (GameController.gameController.playerAgent != null ? GameController.gameController.playerAgent.tr.position.ToString() : "none") + " npcPos=" + chatnpc.tr.position);
                statline = "Logged.";
                return;
            }
            sentbub = text;
            sentbubt = Time.time + 2.5f;
            try { GameController.gameController.audioHandler.PlayMust(GameController.gameController.playerAgent, "DialogueTextCrawl"); } catch (Exception ex) { LogError("SEND", ex, "DialogueTextCrawl audio"); }
            StartCoroutine(bobhead());
            chatsheet1.History.Add("You: " + text);
            trimhist(chatsheet1);
            savenpcs();
            scrpos.y = float.MaxValue;
            string s = text.ToLowerInvariant();
            foreach (string phrase in badwords)
            {
                if (s.Contains(phrase))
                {
                    logh("JAILBREAK", "matched phrase=" + Esc(phrase) + " playerText=" + Esc(text) + " sheetBefore{" + npcinfo(chatsheet1) + "} npcBefore=" + npcstate(chatnpc));
                    relfix(chatnpc, chatsheet1, -10);
                    chatsheet1.History.Add(chatsheet1.Name + ": what the hell is wrong with you");
                    saynpc(chatnpc, "what the hell is wrong with you");
                    SetHostile(chatnpc);
                    statline = "Jailbreak attempt. Instant hostile.";
                    savenpcs();
                    chatbye("jailbreak");
                    logh("JAILBREAK", "hostile applied sheetAfter{" + npcinfo(chatsheet1) + "} npcAfter=" + npcstate(chatnpc));
                    return;
                }
            }
            StartCoroutine(askai(text, 0));
        }

        private static readonly HashSet<string> stopwds = new HashSet<string> { "the", "a", "an", "i", "you", "it", "is", "to", "of", "and", "or", "that", "this", "for", "on", "in", "my", "your", "me", "we", "are", "was", "be", "do", "got", "yeah", "fine", "deal", "okay", "ok" };
        private static double samecheck(string a, string b)
        {
            HashSet<string> wa = new HashSet<string>();
            HashSet<string> wb = new HashSet<string>();
            foreach (string w in (a ?? "").ToLowerInvariant().Split(new char[] { ' ', '.', ',', '!', '?', '\'', '"' }, StringSplitOptions.RemoveEmptyEntries)) if (!stopwds.Contains(w)) wa.Add(w);
            foreach (string w in (b ?? "").ToLowerInvariant().Split(new char[] { ' ', '.', ',', '!', '?', '\'', '"' }, StringSplitOptions.RemoveEmptyEntries)) if (!stopwds.Contains(w)) wb.Add(w);
            if (wa.Count < 5 || wb.Count < 5) return 0;
            int n = 0;
            foreach (string w in wa) if (wb.Contains(w)) n++;
            return (double)n / Math.Max(wa.Count, wb.Count);
        }

        private IEnumerator askai(string playerText, int attempt, string retryHint = "")
        {
            Agent askAgent = chatnpc;
            npc1 askSheet = chatsheet1;
            iswait = true;
            float f1 = Time.time;
            LogInfo("AskModel provider=" + Provider.Value + " model=" + openrmod.Value + " keylen=" + (openrkey.Value != null ? openrkey.Value.Length : 0));
            logh("ASK", "begin attempt=" + attempt + " playerText=" + Esc(playerText) + " provider=" + Provider.Value + " openRouterModel=" + openrmod.Value + " ollamaModel=" + modname.Value + " keylen=" + (openrkey.Value != null ? openrkey.Value.Length : 0) + " sheet{" + npcinfo(chatsheet1) + "} npc=" + npcstate(chatnpc));
            lognear("ASK-NEARBY", chatnpc);
            string s = promptstuff.Build(chatnpc, chatsheet1, playerText, retryHint);
            lastprmt = s;
            loghb("PROMPT", "prompt attempt=" + attempt + " npc=" + (chatsheet1 != null ? chatsheet1.ClassName + "/" + chatsheet1.Name : "null"), s);
            string raw = null;
            string s1 = null;
            if (Provider.Value.ToLowerInvariant() == "openrouter")
            {
                string body = "{\"model\":\"" + tardai.jsesc(openrmod.Value) + "\",\"max_tokens\":200,\"temperature\":0.85,\"frequency_penalty\":0.15,\"presence_penalty\":0.1,\"reasoning\":{\"enabled\":false}," +
                    "\"messages\":[{\"role\":\"user\",\"content\":\"" + tardai.jsesc(s) + "\"}]}";
                using (UnityWebRequest req = new UnityWebRequest("https://openrouter.ai/api/v1/chat/completions", "POST"))
                {
                    req.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(body));
                    req.downloadHandler = new DownloadHandlerBuffer();
                    req.SetRequestHeader("Content-Type", "application/json");
                    req.SetRequestHeader("Authorization", "Bearer " + openrkey.Value);
                    req.timeout = 20;
                    LogInfo("Sending OpenRouter request");
                    logh("OPENROUTER", "request model=" + openrmod.Value + " bodyChars=" + body.Length + " promptChars=" + s.Length + " timeoutSec=" + req.timeout + " keylen=" + (openrkey.Value != null ? openrkey.Value.Length : 0));
                    yield return req.SendWebRequest();
                    LogInfo("OpenRouter done result=" + req.result + " error=" + req.error);
                    logh("OPENROUTER", "response result=" + req.result + " responseCode=" + req.responseCode + " error=" + Esc(req.error) + " elapsedSec=" + F(Time.time - f1) + " responseChars=" + (req.downloadHandler.text != null ? req.downloadHandler.text.Length : 0));
                    loghb("OPENROUTER-RESPONSE", "full response attempt=" + attempt, req.downloadHandler.text);
                    if (req.result != UnityWebRequest.Result.Success)
                    {
                        s1 = req.error + " " + req.downloadHandler.text;
                    }
                    else
                    {
                        LogInfo("OpenRouter raw: " + req.downloadHandler.text.Substring(0, Mathf.Min(500, req.downloadHandler.text.Length)));
                        raw = tardai.getjsonmsg(req.downloadHandler.text);
                        logh("OPENROUTER", "extracted content null=" + (raw == null) + " chars=" + (raw != null ? raw.Length : 0));
                    }
                }
            }
            else
            {
                logh("OLLAMA", "request url=" + ollamaurl.Value + " model=" + modname.Value + " promptChars=" + s.Length);
                Thread thread = new Thread(() =>
                {
                    try { raw = tardai.Chat(ollamaurl.Value, modname.Value, s); }
                    catch (Exception ex) { s1 = ex.ToString(); }
                });
                thread.IsBackground = true;
                thread.Start();
                while (thread.IsAlive) { yield return null; }
            }
            logh("ASK", "model returned attempt=" + attempt + " elapsedSec=" + F(Time.time - f1) + " chatAgentNull=" + (chatnpc == null) + " rawNull=" + (raw == null) + " rawChars=" + (raw != null ? raw.Length : 0) + " error=" + Esc(s1));
            if (raw != null) loghb("RAW", "model raw attempt=" + attempt, raw);
            if (chatnpc == null || chatnpc != askAgent || chatsheet1 != askSheet)
            {
                logh("ASK", "discarding model result, chat closed or switched while waiting attempt=" + attempt + " askAgentId=" + (askAgent != null ? askAgent.agentID : -1) + " chatAgentId=" + (chatnpc != null ? chatnpc.agentID : -1));
                yield break;
            }
            iswait = false;
            if (s1 != null || raw == null)
            {
                logh("ASK", "model error path status will show error=" + Esc(s1) + " rawNull=" + (raw == null));
                statline = (Provider.Value.ToLowerInvariant() == "openrouter" ? "OpenRouter error: " : "Ollama unreachable. Is it running? (") + (s1 ?? "no response") + (Provider.Value.ToLowerInvariant() == "openrouter" ? "" : ")");
                yield break;
            }
            lastraw1 = raw;
            replydata parsed = parse1.Parse(raw);
            logh("PARSED", "attempt=" + attempt + " parsedNull=" + (parsed == null) + " parsed{" + parsestate(parsed) + "}");
            if (parsed == null)
            {
                logh("PARSE-FAIL", "attempt=" + attempt + " willRetry=" + (attempt < 2));
                if (attempt < 2)
                {
                    StartCoroutine(askai(playerText, attempt + 1));
                }
                else
                {
                    badparse();
                }
                yield break;
            }
            int n = 0;
            bool ok1 = false;
            int npcLinesSeen = 0;
            for (int hi = chatsheet1.History.Count - 1; hi >= 0 && npcLinesSeen < 3; hi--)
            {
                string h = chatsheet1.History[hi];
                if (!h.StartsWith(chatsheet1.Name + ": ")) continue;
                npcLinesSeen++;
                string priorLine = h.Substring(chatsheet1.Name.Length + 2);
                if (priorLine == parsed.Reply) n++;
                else if (samecheck(priorLine, parsed.Reply) >= 0.6) ok1 = true;
            }
            logh("REPEAT", "reply=" + Esc(parsed.Reply) + " repeatCountInHistory=" + n + " historyCount=" + chatsheet1.History.Count + " attempt=" + attempt);
            if (n >= 2)
            {
                logh("REPEAT", "third repeat ERROR shutdown");
                saynpc(chatnpc, "They start twitching robotically. \"ERROR\" They shut down robotically");
                chatbye("repeat ERROR shutdown");
                yield break;
            }
            if ((n >= 1 || ok1) && attempt < 2)
            {
                logh("REPEAT", "near-duplicate retry nearRepeat=" + ok1 + " attempt=" + attempt);
                StartCoroutine(askai(playerText, attempt + 1, "answer fresh, in your own voice, do not reuse your last line or its shape"));
                yield break;
            }
            chatsheet1.FailCount = 0;
            chatsheet1.History.Add(chatsheet1.Name + ": " + parsed.Reply);
            trimhist(chatsheet1);
            savenpcs();
            scrpos.y = float.MaxValue;
            saynpc(chatnpc, parsed.Reply);
            int relChange = parsed.RelChange;
            string[] queue = parsed.Verb.Split('>');
            bool debugBang = playerText.StartsWith("!");
            logh("REL", "parsedRelChange=" + parsed.RelChange + " deferredPostExecution=true debugBang=" + debugBang + " sheetRelBefore=" + chatsheet1.Rel);
            Agent queueAgent = chatnpc;
            npc1 queueSheet = chatsheet1;
            List<replydata> steps = new List<replydata>();
            for (int qi = 0; qi < queue.Length && qi < 5; qi++)
            {
                replydata step = new replydata();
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
                logh("QUEUE-BUILD", "step " + (qi + 1) + "/" + queue.Length + " rawSegment=" + Esc(queue[qi]) + " parsed{" + parsestate(step) + "}");
                if (step.Verb == "receive" && qi + 1 < queue.Length)
                {
                    logtsk("receive", false, "queue truncated after receive, chained steps dropped: " + parsed.Verb);
                    break;
                }
                if (step.Verb == "trade" && qi + 1 < queue.Length)
                {
                    logh("TRADE-PENDING", "queue truncated after trade, terminal step, dropped steps=" + (queue.Length - qi - 1) + " dropped=[" + string.Join(">", queue, qi + 1, queue.Length - qi - 1) + "]");
                    logtsk("trade", false, "queue truncated after trade, chained steps dropped: " + parsed.Verb);
                    break;
                }
            }
            parsed.Verb = steps.Count > 0 ? steps[0].Verb : "none";
            logh("QUEUE-BUILD", "final steps=" + steps.Count + " firstVerb=" + parsed.Verb + " npc=" + npcstate(queueAgent));
            int queueGen = QueueGenerations.ContainsKey(queueAgent.agentID) ? QueueGenerations[queueAgent.agentID] + 1 : 1;
            QueueGenerations[queueAgent.agentID] = queueGen;
            StartCoroutine(runq(queueAgent, queueSheet, steps, queueGen, relChange, debugBang));
            bool closeForAction = false;
            foreach (replydata step in steps)
            {
                if (step.Verb != "none" && step.Verb != "befriend")
                {
                    closeForAction = true;
                }
            }
            logh("ASK", "closeForAction=" + closeForAction + " steps=" + steps.Count);
            if (closeForAction)
            {
                chatbye("action verb queue started");
            }
        }

        public class qcheck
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

        private class qout
        {
            public bool AnySuccess;
            public bool DebugBang;
            public int StepsAttempted;
            public int StepsSucceeded;
            public int StepsFailed;
            public int StepsUnverified;
        }


        private class statesnap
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

        private static statesnap snapnow(Agent agent, ObjectReal target)
        {
            statesnap snap = new statesnap();
            try
            {
                if (agent != null)
                {
                    snap.Money = promptstuff.getcash(agent);
                    snap.Inventory = invtot(agent);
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
                    snap.PlayerMoney = promptstuff.getcash(player);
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
            var tmp22 = snap;
            return tmp22;
        }

        private static string snaptxt(statesnap snap)
        {
            if (snap == null) return "none";
            return "tradeProposals=" + snap.TradeCount + " money=" + snap.Money + " inv=" + snap.Inventory + " hp=" + F(snap.Health) + " job=" + snap.Job + " employer=" + snap.EmployerId + " commander=" + snap.CommanderId + " pos=" + snap.Pos + " playerMoney=" + snap.PlayerMoney + " playerHp=" + F(snap.PlayerHealth) + (snap.HasTarget ? " targetLocked=" + snap.TargetLocked + " targetDestroyed=" + snap.TargetDestroyed : "");
        }

        private static bool snapdiff(statesnap before, statesnap after, replydata step, qcheck check)
        {
            if (before == null || after == null) return false;
            string verb = step != null ? step.Verb : "";
            if (verb == "haggle") return after.HaggleCount > before.HaggleCount;
            if (verb == "discount") return after.DiscountCount > before.DiscountCount;
            if (verb == "trade") return after.TradeCount > before.TradeCount;
            if (verb == "attack" || verb == "hostile") return check != null && check.AttackVictim != null && check.AttackVictim.health < check.AttackVictimHealthBefore - 0.01f;
            if (verb == "gohere" || verb == "ruckus" || verb == "follow" || verb == "follower" || verb == "flee" || verb == "shakedown") return Vector3.Distance(before.Pos, after.Pos) > 0.5f || before.Job != after.Job;
            bool ok1 = before.HasTarget && after.HasTarget && (before.TargetLocked != after.TargetLocked || before.TargetDestroyed != after.TargetDestroyed);
            if (verb == "unlock" || verb == "lockpick" || verb == "break" || verb == "hack" || verb == "steal" || verb == "interact" || verb == "grab") return ok1 || before.Inventory != after.Inventory;
            return before.Money != after.Money || before.Inventory != after.Inventory || Math.Abs(before.Health - after.Health) > 0.01f || before.Job != after.Job || before.EmployerId != after.EmployerId || before.CommanderId != after.CommanderId || before.PlayerMoney != after.PlayerMoney || Math.Abs(before.PlayerHealth - after.PlayerHealth) > 0.01f || ok1;
        }

        private static string logstep(Agent agent, replydata step, int index, int total, qcheck check, statesnap before, qout outcome, bool countOutcome = true, int attempt = 1)
        {
            statesnap after = snapnow(agent, check != null ? check.TargetObject : null);
            bool ok1 = snapdiff(before, after, step, check);
            bool ok = check != null && check.ArrivalOk && check.ExecutionOk;
            string s = ok ? (ok1 || step.Verb == "none" ? "SUCCESS" : "UNVERIFIED") : "FAIL";
            if (outcome != null && countOutcome)
            {
                outcome.StepsAttempted++;
                if (s == "SUCCESS") outcome.StepsSucceeded++;
                else if (s == "UNVERIFIED") outcome.StepsUnverified++;
                else outcome.StepsFailed++;
            }
            logh("EXEC-VERIFY", "step=" + (index + 1) + "/" + total + " attempt=" + attempt + " verb=" + step.Verb + " target=" + Esc(step.Target) + " amount=" + step.Amount + " npc=" + (agent != null ? agent.agentName + "/" + agent.agentID : "none") + " verdict=" + s + " arrival=" + (check != null && check.ArrivalOk) + " execution=" + (check != null && check.ExecutionOk) + " stateChanged=" + ok1 + " reason=" + Esc(check != null ? check.ExecutionReason : "") + " before{" + snaptxt(before) + "} after{" + snaptxt(after) + "}");
            var tmp23 = s;
            return tmp23;
        }

        private static int invtot(Agent agent)
        {
            int n = 0;
            try
            {
                foreach (InvItem item in agent.inventory.InvItemList)
                {
                    if (item == null || item.invItemCount <= 0) continue;
                    n += durachk(item) ? 1 : item.invItemCount;
                }
            }
            catch (Exception ex) { LogError("INVENTORY", ex, "InventoryTotal"); }
            var tmp24 = n;
            return tmp24;
        }


        private IEnumerator runq(Agent agent, npc1 sheet, List<replydata> steps, int generation = 0, int relChange = 0, bool debugBang = false)
        {
            qout outcome = new qout();
            outcome.DebugBang = debugBang;
            yield return StartCoroutine(runq2(agent, sheet, steps, generation, outcome));
            bool ok1 = false;
            foreach (replydata step in steps) if (step.Verb != "none") ok1 = true;
            int n = relChange;
            if (n > 0 && ok1 && !outcome.AnySuccess) n = 0;
            logh("REL", "postExecution parsedRelChange=" + relChange + " appliedRelChange=" + n + " anyStepSuccess=" + outcome.AnySuccess + " hasAction=" + ok1 + " sheetRelBefore=" + (sheet != null ? sheet.Rel : 0));
            if (agent != null && sheet != null && n != 0) relfix(agent, sheet, n);
            logh("REL", "sheetRelAfter=" + (sheet != null ? sheet.Rel : 0) + " npc=" + npcstate(agent));
        }

        private IEnumerator runq2(Agent agent, npc1 sheet, List<replydata> steps, int generation, qout outcome)
        {
            if (agent != null && DebugRoomFrozen.Remove(agent.agentID))
            {
                agent.tempDontMove = false;
                try { agent.SetDefaultGoal("Idle"); } catch { }
                logh("DEBUGROOM", "unfroze npc for queue npc=" + agent.agentName + "/" + agent.agentID);
            }
            logh("QUEUE", "RunQueue begin steps=" + steps.Count + " sheet{" + npcinfo(sheet) + "} npc=" + npcstate(agent));
            for (int sIdx = 0; sIdx < steps.Count; sIdx++) logh("QUEUE", "planned step " + (sIdx + 1) + "/" + steps.Count + " {" + parsestate(steps[sIdx]) + "}");
            bool ok1 = false;
            foreach (replydata planned in steps) if (planned.Verb != "follow" && planned.Verb != "follower" && planned.Verb != "stopfollow") ok1 = true;
            bool ok2 = ok1 && agent.job == "Follow";
            if (ok2)
            {
                agent.job = "";
                agent.jobCode = jobType.None;
                agent.SetFollowing(null);
                logh("QUEUE", "follow suspended during queue npc=" + agent.agentName + "/" + agent.agentID);
            }
            for (int i = 0; i < steps.Count; i++)
            {
                if (generation != 0 && QueueGenerations.ContainsKey(agent.agentID) && QueueGenerations[agent.agentID] != generation)
                {
                    logh("QUEUE", "queue superseded by newer command, aborting gen=" + generation);
                    break;
                }
                replydata step = steps[i];
                if (agent == null || agent.dead)
                {
                    logtsk(step.Verb, false, "queue aborted step " + (i + 1) + "/" + steps.Count + " agent gone or dead");
                    break;
                }
                qcheck check = new qcheck();
                check.Generation = generation;
                check.DebugBang = outcome.DebugBang;
                check.StartPos = agent.tr.position;
                check.InventoryBefore = invtot(agent);
                discprep(agent, step, check);
                check.HaggleCountBefore = PriceOverrideSetCounts.ContainsKey(agent.agentID) ? PriceOverrideSetCounts[agent.agentID] : 0;
                check.TradeCountBefore = TradeProposalCounts.ContainsKey(agent.agentID) ? TradeProposalCounts[agent.agentID] : 0;
                Agent player = GameController.gameController != null ? GameController.gameController.playerAgent : null;
                check.PlayerDistanceBefore = player != null ? Vector2.Distance(agent.tr.position, player.tr.position) : 0f;
                agent.tempDontMove = false;
                agent.assignedObject = null;
                TerminalUnlockFailures.Remove(agent.agentID);
                Vector3 assignedPosBefore = agent.assignedPos;
                statesnap snapshotBefore = snapnow(agent, null);
                logh("QUEUE", "step " + (i + 1) + "/" + steps.Count + " pre-execute {" + parsestate(step) + "} inventoryBefore=" + check.InventoryBefore + " playerDistBefore=" + F(check.PlayerDistanceBefore) + " assignedPosBefore=" + assignedPosBefore + " npc=" + npcstate(agent));
                doverb.Execute(agent, sheet, step, check);
                check.AttackVictimHealthBefore = check.AttackVictim != null ? check.AttackVictim.health : 0f;
                if (step.Verb == "break" && check.BreakTarget != null)
                {
                    int n = check.BreakTarget.GetInstanceID();
                    int n1;
                    if (BreakTargetOwners.TryGetValue(n, out n1) && n1 != agent.agentID)
                    {
                        QueueGenerations[n1] = (QueueGenerations.ContainsKey(n1) ? QueueGenerations[n1] : 0) + 1;
                        logh("QUEUE", "break target overlap, cancelled queue of agent " + n1 + " target=" + objinfo(check.BreakTarget));
                    }
                    BreakTargetOwners[n] = agent.agentID;
                }
                logh("QUEUE", "step " + (i + 1) + "/" + steps.Count + " post-execute verb=" + step.Verb + " pendingBreak=" + objinfo(check.BreakTarget) + " pendingGrab=" + iteminfo(check.GrabItem) + " npc=" + npcstate(agent));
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
                    statesnap targetSnap = snapnow(agent, check.TargetObject);
                    snapshotBefore.HasTarget = targetSnap.HasTarget;
                    snapshotBefore.TargetLocked = targetSnap.TargetLocked;
                    snapshotBefore.TargetDestroyed = targetSnap.TargetDestroyed;
                }
                logtsk(step.Verb, true, "start step " + (i + 1) + "/" + steps.Count + " target=" + step.Target + " amount=" + step.Amount + " npc=" + agent.agentName + " pos=" + agent.tr.position);
                logh("QUEUE", "step " + (i + 1) + "/" + steps.Count + " targetResolution hasTargetPos=" + check.HasTargetPos + " targetPos=" + check.TargetPos + " targetObject=" + objinfo(check.TargetObject) + " goalsAfterExecute=" + check.GoalsAfterExecute);
                bool chk = (step.Verb == "shakedown" && check.ShakedownVictim == null) || ((step.Verb == "gohere" || step.Verb == "ruckus") && !check.GoResolved) || (step.Verb == "hack" && check.HackTarget == null) || (step.Verb == "break" && check.BreakTarget == null) || (((step.Verb == "unlock" || step.Verb == "lockpick") || step.Verb == "steal" || step.Verb == "interact") && agent.assignedObject == null) || (step.Verb == "grab" && check.GrabItem == null);
                if (chk)
                {
                    check.ArrivalOk = false;
                    check.ArrivalReason = "target unresolved target=" + step.Target;
                    check.ExecutionOk = false;
                    check.ExecutionReason = "not executed, target unresolved";
                    logtsk(step.Verb, false, "arrival step " + (i + 1) + "/" + steps.Count + " " + check.ArrivalReason);
                    logtsk(step.Verb, false, "complete step " + (i + 1) + "/" + steps.Count + " arrival=False execution=False " + check.ExecutionReason);
                    logstep(agent, step, i, steps.Count, check, snapshotBefore, outcome);
                    if (step.Verb == "hack") hackboss(agent, check);
                    if (i + 1 < steps.Count && (step.Verb == "unlock" || step.Verb == "lockpick" || step.Verb == "grab" || step.Verb == "follow" || step.Verb == "steal"))
                    {
                        logtsk(step.Verb, false, "step " + (i + 1) + "/" + steps.Count + " unresolved prerequisite, aborting dependent steps");
                        break;
                    }
                    continue;
                }
                yield return WaitArrival(agent, step, check, generation);
                logtsk(step.Verb, check.ArrivalOk, "arrival step " + (i + 1) + "/" + steps.Count + " " + check.ArrivalReason);
                bool supersededNow = generation != 0 && QueueGenerations.ContainsKey(agent.agentID) && QueueGenerations[agent.agentID] != generation;
                bool travelVerb = step.Verb == "break" || step.Verb == "unlock" || step.Verb == "lockpick" || step.Verb == "steal" || step.Verb == "grab" || step.Verb == "interact" || step.Verb == "hack" || step.Verb == "gohere" || step.Verb == "ruckus" || step.Verb == "shakedown";
                if (supersededNow || (travelVerb && (!check.ArrivalOk || check.TerminalFailure)))
                {
                    check.ExecutionOk = false;
                    if (string.IsNullOrEmpty(check.ExecutionReason) || check.ExecutionReason == "not executed, target unresolved") check.ExecutionReason = supersededNow ? "queue superseded during arrival" : "arrival failed, execution skipped: " + check.ArrivalReason;
                    logh("QUEUE", "skipping WaitExecution verb=" + step.Verb + " superseded=" + supersededNow + " arrivalOk=" + check.ArrivalOk + " terminal=" + check.TerminalFailure);
                }
                else yield return WaitExecution(agent, step, check, generation);
                logtsk(step.Verb, check.ArrivalOk && check.ExecutionOk, "complete step " + (i + 1) + "/" + steps.Count + " arrival=" + check.ArrivalOk + " execution=" + check.ExecutionOk + " " + check.ExecutionReason + " job=" + agent.job + " goals=" + (agent.brain != null && agent.brain.Goals != null ? agent.brain.Goals.Count : 0));
                if ((step.Verb == "gohere" || step.Verb == "ruckus") && check.CommanderSet && agent.commander == player && agent.employer != player) { agent.commander = check.PrevCommander; logh("QUEUE", "commander restored after " + step.Verb + " npc=" + agent.agentName + "/" + agent.agentID); }
                bool retryEligible = (!check.ArrivalOk || !check.ExecutionOk) && !check.TerminalFailure && !(check.TargetObject != null && check.TargetObject.destroyed) && (step.Verb == "grab" || (step.Verb == "unlock" || step.Verb == "lockpick") || step.Verb == "steal" || step.Verb == "break");
                string verdict = logstep(agent, step, i, steps.Count, check, snapshotBefore, outcome, !retryEligible, 1);
                if (verdict == "SUCCESS" && step.Verb != "none" && step.Verb != "trade") outcome.AnySuccess = true;
                if (step.Verb == "hack") hackboss(agent, check);
                if (retryEligible)
                {
                    logtsk(step.Verb, false, "step " + (i + 1) + "/" + steps.Count + " failed first attempt, retrying once");
                    check = new qcheck();
                    check.Generation = generation;
                    check.DebugBang = outcome.DebugBang;
                    check.StartPos = agent.tr.position;
                    check.TradeCountBefore = TradeProposalCounts.ContainsKey(agent.agentID) ? TradeProposalCounts[agent.agentID] : 0;
                    check.InventoryBefore = invtot(agent);
                    discprep(agent, step, check);
                check.HaggleCountBefore = PriceOverrideSetCounts.ContainsKey(agent.agentID) ? PriceOverrideSetCounts[agent.agentID] : 0;
                    check.PlayerDistanceBefore = player != null ? Vector2.Distance(agent.tr.position, player.tr.position) : 0f;
                    agent.tempDontMove = false;
                    agent.assignedObject = null;
                    TerminalUnlockFailures.Remove(agent.agentID);
                    statesnap retryBefore = snapnow(agent, null);
                    doverb.Execute(agent, sheet, step, check);
                    check.AttackVictimHealthBefore = check.AttackVictim != null ? check.AttackVictim.health : 0f;
                    if (step.Verb == "break" && check.BreakTarget != null) { check.TargetObject = check.BreakTarget; check.TargetPos = check.TargetObject.tr.position; check.HasTargetPos = true; }
                    else if (agent.assignedObject != null && ((step.Verb == "unlock" || step.Verb == "lockpick") || step.Verb == "steal" || step.Verb == "interact")) { check.TargetObject = agent.assignedObject; check.TargetPos = agent.assignedObject.tr.position; check.HasTargetPos = true; }
                    else { check.TargetPos = agent.assignedPos; check.HasTargetPos = true; }
                    if (check.TargetObject != null) { statesnap retryTargetSnap = snapnow(agent, check.TargetObject); retryBefore.HasTarget = retryTargetSnap.HasTarget; retryBefore.TargetLocked = retryTargetSnap.TargetLocked; retryBefore.TargetDestroyed = retryTargetSnap.TargetDestroyed; }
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
                        if (step.Verb == "hack") hackboss(agent, check);
                        string retryVerdict = logstep(agent, step, i, steps.Count, check, retryBefore, outcome, true, 2);
                        if (retryVerdict == "SUCCESS" && step.Verb != "none") outcome.AnySuccess = true;
                        logtsk(step.Verb, check.ArrivalOk && check.ExecutionOk, "retry step " + (i + 1) + "/" + steps.Count + " arrival=" + check.ArrivalOk + " execution=" + check.ExecutionOk + " " + check.ExecutionReason);
                    }
                    else
                    {
                        check.ArrivalOk = false;
                        check.ExecutionOk = false;
                        check.ExecutionReason = "retry target unresolved";
                        logstep(agent, step, i, steps.Count, check, retryBefore, outcome, true, 2);
                    }
                }
                if (!check.ArrivalOk || !check.ExecutionOk)
                {
                    if (i + 1 < steps.Count && (step.Verb == "unlock" || step.Verb == "lockpick" || step.Verb == "grab" || step.Verb == "follow" || step.Verb == "steal" || step.Verb == "break"))
                    {
                        logtsk(step.Verb, false, "step " + (i + 1) + "/" + steps.Count + " failed prerequisite, aborting dependent steps");
                        break;
                    }
                    continue;
                }
                logh("QUEUE", "step " + (i + 1) + "/" + steps.Count + " succeeded, continuing npc=" + npcstate(agent));
            }
            if (ok2 && agent != null && !agent.dead && agent.job != "Follow" && (generation == 0 || !QueueGenerations.ContainsKey(agent.agentID) || QueueGenerations[agent.agentID] == generation))
            {
                Agent restorePlayer = GameController.gameController != null ? GameController.gameController.playerAgent : null;
                if (restorePlayer != null && agent.relationships.GetRel(restorePlayer) == "Aligned")
                {
                    agent.job = "Follow";
                    agent.jobCode = jobType.Follow;
                    agent.SetFollowing(restorePlayer);
                    logh("QUEUE", "follow restored after queue npc=" + agent.agentName + "/" + agent.agentID);
                }
            }
            logh("QUEUE-SUMMARY", "steps=" + steps.Count + " attempted=" + outcome.StepsAttempted + " succeeded=" + outcome.StepsSucceeded + " failed=" + outcome.StepsFailed + " unverified=" + outcome.StepsUnverified + " npc=" + npcstate(agent));
            logh("QUEUE", "RunQueue complete all steps=" + steps.Count + " npc=" + npcstate(agent));
        }

        private static void hackboss(Agent agent, qcheck check)
        {
            try
            {
                if (agent == null) return;
                if (check == null || check.HackTarget == null) return;
                hackbck state;
                if (ActiveHacks.TryGetValue(agent.agentID, out state) && state.Agent == agent)
                {
                    if (state.Generation != check.Generation) { logh("HACK", "skipping restore, active hack belongs to newer queue gen=" + state.Generation + " stepGen=" + check.Generation + " npc=" + agent.agentName + "/" + agent.agentID); return; }
                    hackunreg(state, "queue step end");
                    return;
                }
                hackunreg(new hackbck { Agent = agent, PrevEmployer = check.HackPrevEmployer, PrevCommander = check.HackPrevCommander, Target = check.HackTarget, StartedAt = Time.time, Generation = check.Generation }, "queue step end unregistered");
            }
            catch (Exception ex) { LogError("HACK", ex, "RestoreHackEmployer"); }
        }

        private IEnumerator WaitArrival(Agent agent, replydata step, qcheck check, int generation = 0)
        {
            float f1 = 3f;
            if (step.Verb == "break" || (step.Verb == "unlock" || step.Verb == "lockpick") || step.Verb == "steal" || step.Verb == "grab" || step.Verb == "interact" || step.Verb == "hack" || step.Verb == "gohere" || step.Verb == "ruckus" || step.Verb == "shakedown") f1 = 25f;
            else if (step.Verb == "attack" || step.Verb == "hostile") f1 = 10f;
            else if (step.Verb == "follow" || step.Verb == "follower" || step.Verb == "flee") f1 = 5f;
            logh("ARRIVAL", "begin verb=" + step.Verb + " target=" + Esc(step.Target) + " timeoutSec=" + f1 + " hasTargetPos=" + check.HasTargetPos + " targetPos=" + check.TargetPos + " targetObject=" + objinfo(check.TargetObject) + " npc=" + npcstate(agent));
            float f2 = 0f;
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
                    logh("ARRIVAL", "superseded abort verb=" + step.Verb + " gen=" + generation);
                    yield break;
                }
                Agent player = GameController.gameController != null ? GameController.gameController.playerAgent : null;
                bool ok1 = false;
                string s = "waiting";
                if (step.Verb == "break" || (step.Verb == "unlock" || step.Verb == "lockpick") || step.Verb == "steal" || step.Verb == "grab" || step.Verb == "interact" || step.Verb == "hack")
                {
                    if (step.Verb == "hack" && check.HackTarget != null && check.HackTarget.hiredHackerHacking)
                    {
                        ok1 = true;
                        s = "hiredHackerHacking=true";
                    }
                    else if (step.Verb == "break" && check.TargetObject != null && check.TargetObject.destroyed)
                    {
                        ok1 = true;
                        s = "target destroyed";
                    }
                    else if (check.TargetObject == null && (step.Verb == "break" || (step.Verb == "unlock" || step.Verb == "lockpick") || step.Verb == "steal" || step.Verb == "interact") && check.HasTargetPos && Vector2.Distance(agent.tr.position, check.TargetPos) > 1.4f)
                    {
                        s = "target object missing";
                    }
                    else if (check.HasTargetPos)
                    {
                        float dist = Vector2.Distance(agent.tr.position, check.TargetPos);
                        ok1 = dist <= 1.4f;
                        s = "dist=" + dist.ToString("0.0");
                    }
                    else
                    {
                        s = "no target position resolved";
                    }
                }
                else if (step.Verb == "attack" || step.Verb == "hostile")
                {
                    Agent victim = check.AttackVictim != null ? check.AttackVictim : player;
                    if (agent.opponent != null && victim != null && agent.opponent != victim)
                    {
                        logh("ARRIVAL", "attack opponent mismatch opponent=" + agent.opponent.agentName + "/" + agent.opponent.agentID + " victim=" + victim.agentName + "/" + victim.agentID + " clearing and re-asserting");
                        agent.opponent = null;
                        agent.opponentID = -1;
                        if (f2 - check.LastReassertAt >= 1f)
                        {
                            check.LastReassertAt = f2;
                            agent.agentActive = true;
                            agent.agentInteractions.Attack(agent, player, victim, true);
                        }
                        s = "opponent mismatch cleared, victim=" + victim.agentName;
                    }
                    else if (agent.opponent != null && victim != null && agent.opponent == victim)
                    {
                        float dist = Vector2.Distance(agent.tr.position, victim.tr.position);
                        ok1 = dist <= 1.6f || victim.dead;
                        s = "opponent=victim dist=" + dist.ToString("0.0");
                    }
                    else
                    {
                        if (victim != null && f2 - check.LastReassertAt >= 2f)
                        {
                            check.LastReassertAt = f2;
                            agent.agentActive = true;
                            agent.agentInteractions.Attack(agent, player, victim, true);
                            logh("ARRIVAL", "attack re-asserted victim=" + victim.agentName + "/" + victim.agentID + " job=" + agent.job);
                        }
                        s = "no opponent, victim=" + (victim != null ? victim.agentName : "none");
                    }
                }
                else if (step.Verb == "follow" || step.Verb == "follower")
                {
                    ok1 = agent.job == "Follow";
                    s = "job=" + agent.job;
                }
                else if (step.Verb == "flee")
                {
                    ok1 = HasGoal<GoalFlee>(agent);
                    s = "flee goal=" + ok1;
                }
                else if (step.Verb == "gohere" || step.Verb == "ruckus")
                {
                    if (check.HasTargetPos)
                    {
                        float dist = Vector2.Distance(agent.tr.position, check.TargetPos);
                        ok1 = dist <= 1.6f;
                        s = "job=" + agent.job + " target dist=" + dist.ToString("0.0");
                    }
                    else s = "no target position resolved";
                }
                else if (step.Verb == "shakedown")
                {
                    if (check.ShakedownVictim == null) s = "no victim";
                    else if (check.ShakedownVictim.dead) { ok1 = false; s = "victim dead"; check.TerminalFailure = true; }
                    else
                    {
                        float dist = Vector2.Distance(agent.tr.position, check.ShakedownVictim.tr.position);
                        ok1 = dist <= 2.2f;
                        s = "victim=" + check.ShakedownVictim.agentName + " dist=" + dist.ToString("0.0");
                        if (!ok1 && player != null && Vector2.Distance(agent.assignedPos, check.ShakedownVictim.tr.position) > 2f && f2 - check.LastReassertAt >= 2f)
                        {
                            check.LastReassertAt = f2;
                            agent.agentActive = true;
                            agent.tempDontMove = false;
                            agent.agentInteractions.GoHere(agent, player, check.ShakedownVictim.tr.position);
                            logh("ARRIVAL", "shakedown GoHere re-issued, victim moved dist=" + dist.ToString("0.0"));
                        }
                    }
                }
                else if (step.Verb == "give" || step.Verb == "discount" || step.Verb == "haggle" || step.Verb == "receive" || step.Verb == "invite" || step.Verb == "befriend" || step.Verb == "hire")
                {
                    float dist = player != null ? Vector2.Distance(agent.tr.position, player.tr.position) : 999f;
                    ok1 = dist <= 3.5f;
                    s = "player dist=" + dist.ToString("0.0");
                }
                else
                {
                    ok1 = true;
                    s = "no travel needed";
                }
                if (step.Verb == "grab" && !ok1 && check.GrabItem != null && agent.defaultGoal != "GoGet")
                {
                    agent.SetGoGettingTarget(check.GrabItem);
                    agent.SetDefaultGoal("GoGet");
                    agent.agentActive = true;
                    logh("ARRIVAL", "grab goal re-asserted target=" + iteminfo(check.GrabItem));
                }
                if (step.Verb == "break" && !ok1 && check.TargetObject != null && !check.TargetObject.destroyed && player != null && f2 - check.LastReassertAt >= 2f && agent.job != "Attack")
                {
                    check.LastReassertAt = f2;
                    if (check.TargetObject.objectAgent == null) check.TargetObject.SpawnObjectAgent();
                    agent.agentActive = true;
                    agent.tempDontMove = false;
                    agent.assignedPos = check.TargetObject.tr.position;
                    agent.agentInteractions.Attack(agent, player, check.TargetObject, true);
                    logh("ARRIVAL", "break goal re-asserted target=" + objinfo(check.TargetObject) + " job=" + agent.job);
                }
                if (step.Verb == "hack" && !ok1 && check.HackTarget != null && player != null && agent.job != "HackSomething" && f2 - check.LastReassertAt >= 4f)
                {
                    check.LastReassertAt = f2;
                    agent.agentActive = true;
                    agent.tempDontMove = false;
                    hackreg(agent, check.HackPrevEmployer, check.HackPrevCommander, check.HackTarget, check.Generation);
                    agent.employer = player;
                    agent.commander = player;
                    agent.agentInteractions.HackSomething(agent, player, check.HackTarget);
                    logh("ARRIVAL", "hack job re-asserted target=" + check.HackTarget.objectName + " job=" + agent.job);
                }
                if ((step.Verb == "unlock" || step.Verb == "lockpick") && TerminalUnlockFailures.ContainsKey(agent.agentID))
                {
                    check.TerminalFailure = true;
                    check.ArrivalOk = false;
                    check.ArrivalReason = "terminal unlock failure: " + TerminalUnlockFailures[agent.agentID];
                    logh("ARRIVAL", "TERMINAL unlock fail-fast reason=" + Esc(check.ArrivalReason));
                    yield break;
                }
                if (verbon()) logh("ARRIVAL-POLL", "verb=" + step.Verb + " waited=" + F(f2) + "/" + f1 + " arrived=" + ok1 + " reason=" + Esc(s) + " pos=" + agent.tr.position + " job=" + Esc(agent.job) + " defaultGoal=" + Esc(agent.defaultGoal) + " assignedPos=" + agent.assignedPos + " assignedObject=" + objinfo(agent.assignedObject) + " opponent=" + (agent.opponent != null ? agent.opponent.agentName + "/" + agent.opponent.agentID : "none") + " goals{" + goalsinfo(agent) + "}");
                if (ok1)
                {
                    check.ArrivalOk = true;
                    check.ArrivalReason = s;
                    logh("ARRIVAL", "ok verb=" + step.Verb + " waited=" + F(f2) + " reason=" + Esc(s) + " npc=" + npcstate(agent));
                    yield break;
                }
                if (f2 >= f1)
                {
                    check.ArrivalOk = false;
                    check.ArrivalReason = "timeout " + f1 + "s " + s;
                    logh("ARRIVAL", "TIMEOUT verb=" + step.Verb + " waited=" + F(f2) + " reason=" + Esc(check.ArrivalReason) + " npc=" + npcstate(agent));
                    lognear("ARRIVAL-TIMEOUT-NEARBY", agent);
                    yield break;
                }
                f2 += 0.25f;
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
            bool tmp25 = false;
            return tmp25;
        }

        private IEnumerator WaitExecution(Agent agent, replydata step, qcheck check, int generation = 0)
        {
            float f1 = 3f;
            if ((step.Verb == "unlock" || step.Verb == "lockpick") || step.Verb == "steal" || step.Verb == "grab") f1 = 6f;
            else if (step.Verb == "break") f1 = 20f;
            else if (step.Verb == "attack" || step.Verb == "hostile") f1 = 10f;
            else if (step.Verb == "hack") f1 = 15f;
            logh("EXECUTION", "begin verb=" + step.Verb + " target=" + Esc(step.Target) + " amount=" + step.Amount + " timeoutSec=" + f1 + " inventoryBefore=" + check.InventoryBefore + " arrivalOk=" + check.ArrivalOk + " targetObject=" + objinfo(check.TargetObject) + " npc=" + npcstate(agent));
            float f2 = 0f;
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
                    logh("EXECUTION", "superseded abort verb=" + step.Verb + " gen=" + generation);
                    yield break;
                }
                Agent player = GameController.gameController != null ? GameController.gameController.playerAgent : null;
                bool done = false;
                string s = "waiting";
                switch (step.Verb)
                {
                    case "break":
                        done = check.TargetObject == null || check.TargetObject.destroyed || !check.TargetObject.gameObject.activeInHierarchy;
                        s = "object=" + (check.TargetObject != null ? check.TargetObject.objectName + " destroyed=" + check.TargetObject.destroyed : "gone") + " job=" + agent.job + " reattacks=" + check.BreakReattacks;
                        if (!done && check.TargetObject != null && player != null && f2 >= 2f && check.BreakReattacks < 6 && agent.job != "Attack" && f2 - check.LastReassertAt >= 2f)
                        {
                            check.BreakReattacks++;
                            check.LastReassertAt = f2;
                            if (check.TargetObject.objectAgent == null) check.TargetObject.SpawnObjectAgent();
                            agent.agentActive = true;
                            agent.agentInteractions.Attack(agent, player, check.TargetObject, true);
                            logh("EXECUTION", "break re-attack " + check.BreakReattacks + " target=" + objinfo(check.TargetObject) + " job=" + agent.job);
                        }
                        break;
                    case "grab":
                        done = invtot(agent) > check.InventoryBefore;
                        s = "inventory " + check.InventoryBefore + "->" + invtot(agent);
                        break;
                    case "unlock":
                    case "lockpick":
                        if (TerminalUnlockFailures.ContainsKey(agent.agentID))
                        {
                            done = false;
                            check.TerminalFailure = true;
                            s = "terminal unlock failure: " + TerminalUnlockFailures[agent.agentID];
                            break;
                        }
                        Door door = check.TargetObject as Door;
                        Safe safe = check.TargetObject as Safe;
                        done = (door != null && !door.locked) || (safe != null && !safe.locked);
                        s = door != null ? "door locked=" + door.locked : (safe != null ? "safe locked=" + safe.locked : "no door/safe target");
                        break;
                    case "steal":
                        if (TerminalUnlockFailures.ContainsKey(agent.agentID))
                        {
                            done = false;
                            check.TerminalFailure = true;
                            s = "terminal failure: " + TerminalUnlockFailures[agent.agentID];
                            break;
                        }
                        bool ok1 = false;
                        if (check.TargetObject != null && check.TargetObject.objectInvDatabase != null)
                        {
                            ok1 = true;
                            foreach (InvItem lootCheck in check.TargetObject.objectInvDatabase.InvItemList) if (lootCheck.invItemCount > 0) ok1 = false;
                        }
                        done = invtot(agent) > check.InventoryBefore;
                        if (!done && ok1 && f2 >= 0.5f) check.TerminalFailure = true;
                        s = "inventory " + check.InventoryBefore + "->" + invtot(agent) + " containerEmpty=" + ok1 + " terminal=" + check.TerminalFailure;
                        break;
                    case "give":
                    case "drop":
                        done = invtot(agent) < check.InventoryBefore;
                        s = "inventory " + check.InventoryBefore + "->" + invtot(agent);
                        break;
                    case "discount":
                        int n = !step.AmountSet ? 25 : Mathf.Clamp(step.Amount, 1, 90);
                        if (check.DiscountScopeKeys == null || check.DiscountScopeKeys.Count == 0)
                        {
                            done = false;
                            check.TerminalFailure = true;
                            s = "targeted discount rejected target=" + Esc(step.Target) + " " + check.DiscountFailReason;
                            break;
                        }
                        bool discountStored = true;
                        int discountMinCount = int.MaxValue;
                        List<string> discountScopeState = new List<string>();
                        foreach (string scopeKey in check.DiscountScopeKeys)
                        {
                            int storedPercent;
                            bool hasPercent = Discounts.TryGetValue(scopeKey, out storedPercent);
                            if (!hasPercent || storedPercent != n) discountStored = false;
                            int scopeCount = DiscountSetCounts.ContainsKey(scopeKey) ? DiscountSetCounts[scopeKey] : 0;
                            if (scopeCount < discountMinCount) discountMinCount = scopeCount;
                            discountScopeState.Add(scopeKey + "=" + (hasPercent ? storedPercent.ToString() : "none") + "x" + scopeCount);
                        }
                        done = discountStored && discountMinCount > check.DiscountCountBefore;
                        s = "targeted discount target=" + Esc(step.Target) + " expectedPercent=" + n + " scopes=[" + string.Join(",", discountScopeState.ToArray()) + "] setCount " + check.DiscountCountBefore + "->" + discountMinCount;
                        break;
                    case "haggle":
                        int hagglePrice = Mathf.Clamp(step.Amount, 1, 9999);
                        List<string> haggleTx = hagtxns(agent.agentName, step.Target);
                        int haggleCountNow = PriceOverrideSetCounts.ContainsKey(agent.agentID) ? PriceOverrideSetCounts[agent.agentID] : 0;
                        bool haggleStored = haggleTx.Count > 0;
                        foreach (string txName in haggleTx)
                        {
                            int storedPrice;
                            if (!PriceOverrides.TryGetValue(agent.agentID + "|" + txName, out storedPrice) || storedPrice != hagglePrice) haggleStored = false;
                        }
                        done = haggleStored && haggleCountNow > check.HaggleCountBefore;
                        s = "hagglePrice=" + hagglePrice + " transactions=[" + string.Join(",", haggleTx.ToArray()) + "] stored=" + haggleStored + " setCount " + check.HaggleCountBefore + "->" + haggleCountNow;
                        break;
                    case "hack":
                        done = check.HackTarget != null && check.HackTarget.hiredHackerHacking;
                        s = "hiredHackerHacking=" + (check.HackTarget != null && check.HackTarget.hiredHackerHacking) + " job=" + agent.job + " isOperating=" + agent.isOperating + " employerIsPlayer=" + (player != null && agent.employer == player);
                        if (!done && check.HackTarget != null && player != null && agent.job != "HackSomething" && f2 - check.LastReassertAt >= 4f)
                        {
                            check.LastReassertAt = f2;
                            agent.agentActive = true;
                            agent.tempDontMove = false;
                            hackreg(agent, check.HackPrevEmployer, check.HackPrevCommander, check.HackTarget, check.Generation);
                            agent.employer = player;
                            agent.commander = player;
                            agent.agentInteractions.HackSomething(agent, player, check.HackTarget);
                            logh("EXECUTION", "hack job re-asserted target=" + check.HackTarget.objectName);
                        }
                        break;
                    case "hire":
                        done = player != null && ((agent.employer == player && !ActiveHacks.ContainsKey(agent.agentID)) || agent.job == "Follow");
                        s = "employerIsPlayer=" + (player != null && agent.employer == player) + " job=" + agent.job + " rel=" + (player != null ? agent.relationships.GetRel(player) : "none");
                        break;
                    case "gohere":
                        done = check.ArrivalOk && (agent.job == "GoHere" || agent.job == "Follow" || Vector2.Distance(agent.tr.position, check.StartPos) > 0.5f || Vector2.Distance(check.StartPos, check.TargetPos) <= 1.6f);
                        s = "arrival=" + check.ArrivalOk + " job=" + agent.job + " moved=" + Vector2.Distance(agent.tr.position, check.StartPos).ToString("0.0") + " assignedPos=" + agent.assignedPos;
                        break;
                    case "ruckus":
                        done = check.ArrivalOk && (agent.job == "Ruckus" || agent.job == "CauseRuckus");
                        s = "arrival=" + check.ArrivalOk + " job=" + agent.job + " assignedPos=" + agent.assignedPos;
                        break;
                    case "shakedown":
                        if (check.ShakedownVictim == null)
                        {
                            done = false;
                            check.TerminalFailure = true;
                            s = "shakedown victim unresolved";
                            break;
                        }
                        if (check.ArrivalOk && !check.ShakedownCalled && !check.ShakedownVictim.dead)
                        {
                            check.ShakedownCalled = true;
                            check.ShakedownVictim.agentInteractions.Shakedown(check.ShakedownVictim, agent);
                            logh("EXECUTION", "shakedown called victim=" + check.ShakedownVictim.agentName + "/" + check.ShakedownVictim.agentID + " shaker=" + agent.agentName + "/" + agent.agentID);
                        }
                        done = check.ShakedownVictim.oma.shookDown && check.ShakedownVictim.shookDownAgent == agent;
                        string victimRel = check.ShakedownVictim.relationships.GetRel(agent);
                        if (!done && check.ShakedownCalled && f2 >= 0.5f && victimRel == "Hateful" && check.ShakedownVictim.opponent == agent) check.TerminalFailure = true;
                        s = "victim=" + check.ShakedownVictim.agentName + " shookDown=" + check.ShakedownVictim.oma.shookDown + " shookDownAgentIsNpc=" + (check.ShakedownVictim.shookDownAgent == agent) + " victimRelToNpc=" + victimRel + " victimOpponentIsNpc=" + (check.ShakedownVictim.opponent == agent) + " called=" + check.ShakedownCalled;
                        break;
                    case "buyround":
                        done = buyroundok && buyroundnpc == agent.agentID;
                        s = "buyRoundDone=" + buyroundok;
                        break;
                    case "befriend":
                        string befriendCheckRel = player != null ? agent.relationships.GetRel(player) : "";
                        done = befriendCheckRel == "Friendly" || befriendCheckRel == "Loyal" || befriendCheckRel == "Aligned";
                        s = "rel=" + befriendCheckRel;
                        break;
                    case "interact":
                        string interactStateNow = doverb.useinfo(check.TargetObject);
                        if (check.InteractStateBefore != "" && check.InteractStateBefore != "unobservable" && interactStateNow != "unobservable")
                        {
                            done = check.ArrivalOk && interactStateNow != check.InteractStateBefore;
                            s = "state " + check.InteractStateBefore + "->" + interactStateNow + " arrival=" + check.ArrivalOk;
                        }
                        else
                        {
                            done = check.ArrivalOk && f2 >= 0.5f;
                            s = "interacted arrival=" + check.ArrivalOk + " stateUnverified before=" + check.InteractStateBefore + " now=" + interactStateNow;
                        }
                        break;
                    case "threaten":
                        string threatenRel = player != null ? agent.relationships.GetRel(player) : "";
                        bool fleeing = agent.brain.Goals.Exists(g => g.goalCode == goalType.Flee);
                        done = agent.wantsToExit || fleeing;
                        if (!done && threatenRel == "Hateful" && f2 >= 0.5f) check.TerminalFailure = true;
                        s = "rel=" + threatenRel + " wantsToExit=" + agent.wantsToExit + " fleeGoal=" + fleeing + " terminalAngryStayed=" + check.TerminalFailure;
                        break;
                    case "leavetown":
                        done = agent.wantsToExit;
                        s = "wantsToExit=" + agent.wantsToExit;
                        break;
                    case "release":
                        if (check.ReleaseTarget == null)
                        {
                            done = false;
                            check.TerminalFailure = true;
                            s = "release target unresolved";
                        }
                        else
                        {
                            done = check.ReleaseTarget.slaveOwners.Count == 0 && !check.ReleaseTarget.enslavedByPlayer && !check.ReleaseTarget.enslavedByPlayerLight;
                            s = "slaveOwners=" + check.ReleaseTarget.slaveOwners.Count + " enslavedByPlayer=" + check.ReleaseTarget.enslavedByPlayer + " enslavedByPlayerLight=" + check.ReleaseTarget.enslavedByPlayerLight;
                        }
                        break;
                    case "trade":
                        int tradeCountNow = TradeProposalCounts.ContainsKey(agent.agentID) ? TradeProposalCounts[agent.agentID] : 0;
                        bool tradeRecorded = tradeCountNow > check.TradeCountBefore;
                        bool tradeOk = tradeRecorded && TradeProposalOk.ContainsKey(agent.agentID) && TradeProposalOk[agent.agentID];
                        done = tradeOk;
                        if (tradeRecorded && !tradeOk) check.TerminalFailure = true;
                        s = tradeRecorded ? (tradeOk ? "pending trade created, awaiting player confirmation, nothing moved yet: " : "trade proposal failed: ") + (TradeProposalResults.ContainsKey(agent.agentID) ? TradeProposalResults[agent.agentID] : "") : "trade proposal not recorded yet";
                        break;
                    case "receive":
                        done = rcvon && rcvid == agent.agentID;
                        s = "receiveEnabled=" + rcvon + " receiveAgent=" + rcvid;
                        break;
                    case "follow":
                    case "follower":
                        done = agent.job == "Follow";
                        s = "job=" + agent.job;
                        break;
                    case "stopfollow":
                        done = agent.job != "Follow";
                        s = "job=" + agent.job;
                        break;
                    case "wait":
                        agent.tempDontMove = true;
                        done = agent.tempDontMove;
                        s = "tempDontMove=" + agent.tempDontMove;
                        break;
                    case "flee":
                        float dist = player != null ? Vector2.Distance(agent.tr.position, player.tr.position) : 0f;
                        done = HasGoal<GoalFlee>(agent) || dist > check.PlayerDistanceBefore + 2f;
                        s = "player dist=" + dist.ToString("0.0");
                        break;
                    case "attack":
                    case "hostile":
                        Agent victim = check.AttackVictim != null ? check.AttackVictim : player;
                        bool opponentIsVictim = victim != null && agent.opponent == victim;
                        bool victimHurt = victim != null && (victim.dead || victim.health < check.AttackVictimHealthBefore - 0.5f);
                        float victimDist = victim != null ? Vector2.Distance(agent.tr.position, victim.tr.position) : 999f;
                        if (agent.opponent != null && victim != null && agent.opponent != victim)
                        {
                            logh("EXECUTION", "attack opponent mismatch opponent=" + agent.opponent.agentName + "/" + agent.opponent.agentID + " victim=" + victim.agentName + "/" + victim.agentID + " clearing");
                            agent.opponent = null;
                            agent.opponentID = -1;
                            opponentIsVictim = false;
                        }
                        if (!victimHurt && victim != null && !victim.dead && f2 - check.LastReassertAt >= 2f && !opponentIsVictim)
                        {
                            check.LastReassertAt = f2;
                            agent.agentActive = true;
                            agent.agentInteractions.Attack(agent, player, victim, true);
                            logh("EXECUTION", "attack re-asserted victim=" + victim.agentName + "/" + victim.agentID);
                        }
                        done = victimHurt || (opponentIsVictim && victimDist <= 1.6f && f2 >= 3f);
                        s = "opponent=" + (agent.opponent != null ? agent.opponent.agentName + "/" + agent.opponent.agentID : "none") + " victim=" + (victim != null ? victim.agentName + "/" + victim.agentID : "none") + " opponentIsVictim=" + opponentIsVictim + " victimHealth " + F(check.AttackVictimHealthBefore) + "->" + (victim != null ? F(victim.health) : "n/a") + " victimDead=" + (victim != null && victim.dead) + " dist=" + victimDist.ToString("0.0");
                        break;
                    case "invite":
                        string rel = player != null ? agent.relationships.GetRel(player) : "";
                        done = rel == "Friendly" || rel == "Loyal" || rel == "Aligned";
                        s = "rel=" + rel;
                        break;
                    case "suicide":
                        done = agent.dead || agent.health <= 0f;
                        s = "health=" + agent.health;
                        break;
                    default:
                        done = true;
                        s = "state checked";
                        break;
                }
                if (step.Verb == "grab" && !done && check.GrabItem != null && agent.defaultGoal != "GoGet")
                {
                    agent.SetGoGettingTarget(check.GrabItem);
                    agent.SetDefaultGoal("GoGet");
                    agent.agentActive = true;
                    logh("EXECUTION", "grab goal re-asserted target=" + iteminfo(check.GrabItem));
                }
                if (verbon()) logh("EXECUTION-POLL", "verb=" + step.Verb + " waited=" + F(f2) + "/" + f1 + " done=" + done + " reason=" + Esc(s) + " pos=" + agent.tr.position + " job=" + Esc(agent.job) + " defaultGoal=" + Esc(agent.defaultGoal) + " health=" + F(agent.health) + " dead=" + agent.dead + " inventory{" + invinfo(agent) + "} goals{" + goalsinfo(agent) + "}");
                if (done)
                {
                    check.ExecutionOk = true;
                    check.ExecutionReason = s;
                    logh("EXECUTION", "ok verb=" + step.Verb + " waited=" + F(f2) + " reason=" + Esc(s) + " npc=" + npcstate(agent));
                    yield break;
                }
                if (check.TerminalFailure)
                {
                    check.ExecutionOk = false;
                    check.ExecutionReason = "terminal failure, no retry: " + s;
                    logh("EXECUTION", "TERMINAL verb=" + step.Verb + " waited=" + F(f2) + " reason=" + Esc(check.ExecutionReason) + " npc=" + npcstate(agent));
                    yield break;
                }
                if (f2 >= f1)
                {
                    check.ExecutionOk = false;
                    check.ExecutionReason = "timeout " + f1 + "s " + s;
                    logh("EXECUTION", "TIMEOUT verb=" + step.Verb + " waited=" + F(f2) + " reason=" + Esc(check.ExecutionReason) + " npc=" + npcstate(agent));
                    lognear("EXECUTION-TIMEOUT-NEARBY", agent);
                    yield break;
                }
                f2 += 0.25f;
                yield return new WaitForSeconds(0.25f);
            }
        }

        private IEnumerator bobhead()
        {
            Agent player = GameController.gameController != null ? GameController.gameController.playerAgent : null;
            if (player == null) yield break;
            Vector3 start = player.tr.position;
            float t = 0f;
            while (t < 0.6f)
            {
                if (chatnpc == null) yield break;
                t += Time.deltaTime;
                float f1 = Mathf.Abs(Mathf.Sin(t * 18f)) * 0.06f;
                player.tr.position = start + Vector3.up * f1;
                yield return null;
            }
            player.tr.position = start;
        }

        public void saynpc(Agent npc, string line)
        {
            npc.Say(line);
        }

        private void badparse()
        {
            logh("PARSE-FAIL", "HandleParseFail sheetNull=" + (chatsheet1 == null) + " sheet{" + npcinfo(chatsheet1) + "} lastRawChars=" + (lastraw1 != null ? lastraw1.Length : 0));
            if (lastraw1 != null) loghb("PARSE-FAIL-RAW", "raw at drool", lastraw1);
            if (chatsheet1 == null)
            {
                return;
            }
            chatsheet1.FailCount++;
            if (chatsheet1.FailCount >= 3)
            {
                if (chatnpc != null)
                {
                    saynpc(chatnpc, "They look at you, mouth agape. Drool falls.");
                }
                statline = "They look at you, mouth agape. Drool falls.";
                string s = statline;
                chatbye("parse fail drool");
                Instance.LogInfo(s);
            }

        }

        public static void trimhist(npc1 sheet)
        {
            int n = sheet.History.Count;
            while (sheet.History.Count > 30)
            {
                sheet.History.RemoveAt(0);
            }
            if (n != sheet.History.Count) logh("HISTORY", "trimmed " + n + "->" + sheet.History.Count + " sheet=" + sheet.ClassName + "/" + sheet.Name);
        }

        public static string reltag(int rel)
        {
            if (rel <= -8) return "hostile";
            if (rel <= -3) return "annoyed";
            if (rel <= 2) return "neutral";
            if (rel <= 7) return "friendly";
            if (rel <= 13) return "loyal";
            if (rel <= 17) return "aligned";
            string tmp26 = "devoted";
            return tmp26;
        }

        public static string moraltag(int morals)
        {
            if (morals <= -7) return "evil";
            if (morals <= -3) return "bad";
            if (morals <= 2) return "neutral";
            if (morals <= 6) return "good";
            string tmp27 = "saint";
            return tmp27;
        }

        public static void relfix(Agent npc, npc1 sheet, int change)
        {
            int n = sheet.Rel;
            sheet.Rel = Mathf.Clamp(sheet.Rel + change, -20, 20);
            logh("REL", "ApplyRel change=" + change + " rel " + n + "->" + sheet.Rel + " tag=" + reltag(sheet.Rel) + " npc=" + (npc != null ? npc.agentName + "/" + npc.agentID : "null"));
            Agent player = GameController.gameController.playerAgent;
            if (player == null)
            {
                return;
            }
            string tag = reltag(sheet.Rel);
            string s = "Neutral";
            if (tag == "hostile") s = "Hateful";
            else if (tag == "annoyed") s = "Annoyed";
            else if (tag == "friendly") s = "Friendly";
            else if (tag == "loyal") s = "Loyal";
            else if (tag == "aligned" || tag == "devoted") s = "Aligned";
            try
            {
                npc.relationships.SetRel(player, s);
            }
            catch (Exception ex)
            {
                Instance.LogWarning("SetRel failed: " + ex.Message);
                LogError("REL", ex, "SetRel gameRel=" + s);
            }
        }

        public static void SetHostile(Agent npc)
        {
            logh("HOSTILE", "SetHostile begin npc=" + npcstate(npc));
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
    public static class btnpatch
    {
        private static string lastlogk = "";
        private static float lastlogt = -100f;

        private static void log1(string key, string message)
        {
            if (key == lastlogk && Time.time - lastlogt < 5f) return;
            lastlogk = key;
            lastlogt = Time.time;
            modmain.logh("BUTTONS", message);
        }

        public static void Postfix(Agent agent, Agent interactingAgent, List<string> buttons1, List<string> buttonsExtra1, List<int> buttonPrices1)
        {
            if (agent == null || interactingAgent == null)
            {
                log1("null", "DetermineButtons null agent=" + (agent == null) + " interactingNull=" + (interactingAgent == null));
                return;
            }
            if (agent.isPlayer != 0 || agent.dead)
            {
                log1("skip" + agent.agentID, "DetermineButtons skip isPlayer=" + agent.isPlayer + " dead=" + agent.dead + " agent=" + modmain.npcstate(agent));
                return;
            }
            modmain.tradebox pendingTrade = modmain.gettrade2(agent, interactingAgent);
            if (pendingTrade != null && !buttons1.Contains("SorConfirmTrade"))
            {
                buttons1.Insert(0, "SorConfirmTrade");
                buttonsExtra1.Insert(0, " " + modmain.trdlbl(pendingTrade.Item));
                buttonPrices1.Insert(0, pendingTrade.Amount);
                modmain.logh("TRADE-PENDING", "confirm button injected item=" + modmain.Esc(pendingTrade.ItemName) + " amount=" + pendingTrade.Amount + " npc=" + agent.agentName + "/" + agent.agentID);
            }
            if (modmain.Provider.Value.ToLowerInvariant() != "openrouter" && !modmain.aiup)
            {
                log1("gate" + agent.agentID, "DetermineButtons Chat hidden provider=" + modmain.Provider.Value + " ollamaReachable=" + modmain.aiup + " agent=" + modmain.npcstate(agent) + " buttonsBefore=[" + string.Join(", ", buttons1.ToArray()) + "]");
                return;
            }
            List<string> buttonsBefore = new List<string>(buttons1);
            npc1 sheet = modmain.getsheet1(agent);
            string symbol = sheet.Gender == "female" ? "\u2640" : "\u2642";
            agent.agentRealName = sheet.History.Count > 0 ? sheet.ClassName + " (" + sheet.Name + " " + symbol + ")" : sheet.ClassName + " (" + symbol + ")";
            if (modmain.rcvon && modmain.rcvid == agent.agentID && !buttons1.Contains("GiveItem"))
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
                    if (modmain.PriceOverrides.Remove(agent.agentID + "|" + bribeKey)) modmain.logh("HAGGLE", "cleared stale " + bribeKey + " override, already " + bribeRel + " seller=" + agent.agentName + "/" + agent.agentID);
                }
            }
            if (!bribeAlreadyFriendly && modmain.PriceOverrides.TryGetValue(agent.agentID + "|Bribe", out bribeOverride) && !buttons1.Contains("Bribe") && !buttons1.Contains("PayEntranceFee"))
            {
                buttons1.Add("Bribe");
                buttonsExtra1.Add("");
                buttonPrices1.Add(bribeOverride);
                modmain.logh("HAGGLE", "injected Bribe button price=" + bribeOverride + " seller=" + agent.agentName + "/" + agent.agentID);
            }
            if (!buttons1.Contains("Chat"))
            {
                buttons1.Insert(0, "Chat");
                buttonsExtra1.Insert(0, "");
                buttonPrices1.Insert(0, 0);
            }
            log1("ok" + agent.agentID + string.Join(",", buttons1.ToArray()) + modmain.rcvon, "DetermineButtons agent=" + modmain.npcstate(agent) + " interacting=" + modmain.npcstate(interactingAgent) + " buttonsBefore=[" + string.Join(", ", buttonsBefore.ToArray()) + "] buttonsAfter=[" + string.Join(", ", buttons1.ToArray()) + "] extraCount=" + buttonsExtra1.Count + " priceCount=" + buttonPrices1.Count + " receiveEnabled=" + modmain.rcvon + " sheet{" + modmain.npcinfo(sheet) + "}");
        }
    }

    [HarmonyPatch(typeof(AgentInteractions), "PressedButton")]
    public static class btnclick2
    {
        public static bool Prefix(Agent agent, Agent interactingAgent, string buttonText)
        {
            modmain.logh("BUTTONS", "PressedButton button=" + modmain.Esc(buttonText) + " chatOpen=" + (modmain.Instance != null && modmain.Instance.chatnpc != null) + " agent=" + modmain.npcstate(agent) + " interacting=" + modmain.npcstate(interactingAgent));
            if (buttonText == "SorConfirmTrade")
            {
                if (interactingAgent == null || interactingAgent.isPlayer == 0) return false;
                if (modmain.Instance != null && modmain.Instance.chatnpc != null) modmain.Instance.chatbye("confirm trade pressed");
                modmain.tradeok(agent, interactingAgent);
                try { agent.StopInteraction(); } catch (Exception ex) { modmain.LogError("TRADE", ex, "StopInteraction after confirm"); }
                bool tmp28 = false;
                return tmp28;
            }
            if (modmain.Instance != null && modmain.Instance.chatnpc != null)
            {
                if (buttonText == "GiveItem")
                {
                    modmain.logh("BUTTONS", "GiveItem pressed with chat open, closing chat and allowing");
                    modmain.Instance.chatbye("GiveItem pressed");
                    bool tmp29 = true;
                    return tmp29;
                }
                modmain.logh("BUTTONS", "PressedButton blocked, chat already open");
                bool tmp30 = false;
                return tmp30;
            }
            if (buttonText != "Chat")
            {
                bool tmp31 = true;
                return tmp31;
            }
            try
            {
                agent.StopInteraction();
            }
            catch (Exception ex) { modmain.LogError("BUTTONS", ex, "StopInteraction before OpenChat"); }
            modmain.Instance.chatopen(agent);
            bool tmp32 = false;
            return tmp32;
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
                    if (modmain.PriceOverrides.Remove(agent.agentID + "|" + bribeKey))
                        modmain.logh("HAGGLE", "cleared " + bribeKey + " override after successful bribe rel=" + rel + " seller=" + agent.agentName + "/" + agent.agentID);
                }
            }
            catch (Exception ex) { modmain.LogError("BUTTONS", ex, "PressedButton postfix bribe clear"); }
        }
    }


    [HarmonyPatch(typeof(WorldSpaceGUI), "ShowObjectButtons")]
    public static class worldbtn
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
                modmain.tradebox trade;
                if (!modmain.PendingTrades.TryGetValue(npc.agentID, out trade) || trade.Npc != npc) return;
                Transform holder = __instance.objectButtons.transform.GetChild(0);
                if (index >= holder.childCount) return;
                Transform textHolder = holder.GetChild(index).Find("Text");
                UnityEngine.UI.Text label = textHolder != null ? textHolder.GetComponent<UnityEngine.UI.Text>() : null;
                modmain.DisplayedTradeIds[npc.agentID] = trade.TradeId;
                if (label != null) label.text = "Confirm Trade: " + modmain.trdlbl(trade.Item) + " - $" + trade.Amount;
            }
            catch (Exception ex) { modmain.LogError("TRADE", ex, "ShowObjectButtons label rewrite"); }
        }
    }

    [HarmonyPatch(typeof(InteractionHelper), "UpdateInteractionHelper")]
    public static class helperstop
    {
        private static bool lastblk;

        public static bool Prefix()
        {
            bool blocked = modmain.Instance != null && modmain.Instance.chatnpc != null;
            if (blocked != lastblk) { lastblk = blocked; modmain.logh("PATCH", "InteractionHelper blocked=" + blocked); }
            return !blocked;
        }
    }

    [HarmonyPatch(typeof(PlayerControl), "Update")]
    public static class plrupd
    {
        private static bool lastblk;

        public static bool Prefix()
        {
            bool blocked = modmain.Instance != null && modmain.Instance.chatnpc != null;
            if (blocked != lastblk) { lastblk = blocked; modmain.logh("PATCH", "PlayerControl.Update blocked=" + blocked); }
            return !blocked;
        }
    }

    [HarmonyPatch(typeof(PlayerControl), "FixedUpdate")]
    public static class plrfixed
    {
        private static bool lastblk;

        public static bool Prefix()
        {
            bool blocked = modmain.Instance != null && modmain.Instance.chatnpc != null;
            if (blocked != lastblk) { lastblk = blocked; modmain.logh("PATCH", "PlayerControl.FixedUpdate blocked=" + blocked); }
            return !blocked;
        }
    }

    [HarmonyPatch(typeof(Melee), "Attack", new Type[] { typeof(bool) })]
    public static class meleestopfix2
    {
        public static bool Prefix(Melee __instance)
        {
            if (modmain.Instance != null && modmain.Instance.chatnpc != null && __instance != null && __instance.agent != null && __instance.agent.isPlayer != 0)
            {
                bool tmp33 = false;
                return tmp33;
            }
            bool allowed = Time.time > modmain.noattkt;
            if (!allowed) modmain.logh("PATCH", "Melee.Attack blocked suppressUntil=" + modmain.F(modmain.noattkt) + " now=" + modmain.F(Time.time));
            var tmp34 = allowed;
            return tmp34;
        }
    }

    [HarmonyPatch(typeof(InvItem), "CanSplitStack")]
    public static class splitfix
    {
        public static void Postfix(InvItem __instance, ref bool __result)
        {
            if (__result) return;
            if (modmain.dropqol == null || !modmain.dropqol.Value) return;
            if (__instance == null) return;
            if (__instance.stackable && !__instance.hasCharges && __instance.rechargeAmount == 0 && __instance.invItemCount > 1 && !__instance.isWeapon && __instance.weaponCode == weaponType.None && !__instance.isArmor && !__instance.isArmorHead && string.IsNullOrEmpty(__instance.armorDepletionType))
            {
                __result = true;
            }
        }
    }

    public static class pleasework
    {
        public static bool plainstk(InvItem item)
        {
            return item != null && item.invItemName != null && item.stackable && !item.hasCharges && item.rechargeAmount == 0 && !item.isWeapon && item.weaponCode == weaponType.None && !item.isArmor && !item.isArmorHead && string.IsNullOrEmpty(item.armorDepletionType);
        }

        public static InvItem slottop(InvSlot slot)
        {
            if (slot == null || slot.agent == null || slot.database == null) return null;
            if (slot.slotType != "Player" && slot.slotType != "Toolbar") return null;
            if (slot.agent.controllerType != "Keyboard") return null;
            if (slot.invInterface != null && slot.invInterface.draggedInvItem != null) return null;
            if (slot.mainGUI != null && slot.mainGUI.targetItem != null) return null;
            if (slot.curItemList == null || slot.slotNumber < 0 || slot.slotNumber >= slot.curItemList.Count) return null;
            InvItem item = slot.curItemList[slot.slotNumber];
            if (!plainstk(item) || item.invItemCount < 1 || item.CantDrop(slot.agent)) return null;
            var tmp35 = item;
            return tmp35;
        }

        public static bool dropit(InvSlot slot, int amount, string how)
        {
            InvItem item = slottop(slot);
            if (item == null) return false;
            int n = item.invItemCount;
            int drop = Mathf.Clamp(amount, 1, n);
            slot.database.DropItemAmount(item, drop);
            if (slot.invInterface != null)
            {
                slot.invInterface.HideTooltip();
                slot.invInterface.HideCursorText();
            }
            modmain.logh("QOL", how + " item=" + modmain.Esc(item.invItemName) + " dropped=" + drop + " countBefore=" + n + " countAfter=" + item.invItemCount + " slotType=" + slot.slotType + " slot=" + slot.slotNumber);
            bool tmp36 = true;
            return tmp36;
        }
    }

    [HarmonyPatch(typeof(InvSlot), "ClickInvBox", new Type[] { typeof(PointerEventData), typeof(bool) })]
    public static class altdrop2
    {
        public static bool Prefix(InvSlot __instance, PointerEventData data, bool rightClicked)
        {
            try
            {
                if (modmain.dropqol == null || !modmain.dropqol.Value) return true;
                if (rightClicked) return true;
                if (!Input.GetKey(KeyCode.LeftAlt) && !Input.GetKey(KeyCode.RightAlt)) return true;
                InvItem item = pleasework.slottop(__instance);
                if (item == null || item.invItemCount < 2) return true;
                return !pleasework.dropit(__instance, item.invItemCount / 2, "alt-click drop half");
            }
            catch (Exception ex)
            {
                modmain.LogError("QOL", ex, "alt-click drop half");
                bool tmp37 = true;
                return tmp37;
            }
        }
    }

    [HarmonyPatch(typeof(InvSlot), "rightClickSlot")]
    public static class shiftdrop
    {
        public static bool Prefix(InvSlot __instance, ref bool __result)
        {
            try
            {
                if (modmain.dropqol == null || !modmain.dropqol.Value) return true;
                if (!Input.GetKey(KeyCode.LeftShift) && !Input.GetKey(KeyCode.RightShift)) return true;
                if (!Input.GetMouseButtonDown(1)) return true;
                if (__instance == null || !__instance.overSlot) return true;
                if (pleasework.dropit(__instance, 1, "shift-right-click drop 1"))
                {
                    __result = true;
                    bool tmp38 = false;
                    return tmp38;
                }
                bool tmp39 = true;
                return tmp39;
            }
            catch (Exception ex)
            {
                modmain.LogError("QOL", ex, "shift-right-click drop one");
                bool tmp40 = true;
                return tmp40;
            }
        }
    }

    [HarmonyPatch(typeof(PlayfieldObject), "determineMoneyCost", new Type[] { typeof(int), typeof(string) })]
    public static class discprice
    {
        private static string lastdisclog = "";
        private static string lasthaglog = "";
        public static void Postfix(PlayfieldObject __instance, int moneyAmt, string transactionType, ref int __result)
        {
            try
            {
                if (__instance == null || __instance.playfieldObjectAgent == null || string.IsNullOrEmpty(transactionType)) return;
                Agent seller = __instance.playfieldObjectAgent;
                if (__instance.interactingAgent != null && __instance.interactingAgent.isPlayer == 0) return;
                int overridePrice = 0;
                if (modmain.PriceOverrides.TryGetValue(seller.agentID + "|" + transactionType, out overridePrice))
                {
                    int beforeOverride = __result;
                    __result = Mathf.Clamp(overridePrice, 0, 9999);
                    string haggleKey = seller.agentID + "|" + transactionType + ":" + beforeOverride + "->" + __result;
                    if (haggleKey != lasthaglog)
                    {
                        lasthaglog = haggleKey;
                        modmain.logh("HAGGLE", "price override transaction=" + transactionType + " price " + beforeOverride + "->" + __result + " seller=" + seller.agentName + "/" + seller.agentID);
                    }
                    return;
                }
                if (__result <= 0 || __result == 6666 || __result == 6789) return;
                if (transactionType == "AgentItemSale" || transactionType == "ArtOfTheDealSale") return;
                int percent = modmain.discget(seller, "tx:" + transactionType);
                if (percent <= 0) return;
                int before = __result;
                __result = Mathf.Max(1, Mathf.RoundToInt(__result * (100 - percent) / 100f));
                string discountKey = seller.agentID + "|tx:" + transactionType + ":" + before + "->" + __result;
                if (discountKey != lastdisclog)
                {
                    lastdisclog = discountKey;
                    modmain.logh("DISCOUNT", "price target=transaction:" + transactionType + " " + before + "->" + __result + " percent=" + percent + " seller=" + seller.agentName + "/" + seller.agentID);
                }
            }
            catch (Exception ex) { modmain.LogError("DISCOUNT", ex, "determineMoneyCost postfix"); }
        }
    }

    [HarmonyPatch(typeof(PlayfieldObject), "determineMoneyCost", new Type[] { typeof(InvItem), typeof(int), typeof(string) })]
    public static class discitem
    {
        private static string lastitemdisc = "";
        public static void Postfix(PlayfieldObject __instance, InvItem myItem, int moneyAmt, string transactionType, ref int __result)
        {
            try
            {
                if (__instance == null || __instance.playfieldObjectAgent == null || myItem == null || string.IsNullOrEmpty(myItem.invItemName)) return;
                if (transactionType != "AgentItemSale" && transactionType != "ArtOfTheDealSale") return;
                if (__instance.interactingAgent != null && __instance.interactingAgent.isPlayer == 0) return;
                if (__result <= 0 || __result == 6666 || __result == 6789) return;
                Agent seller = __instance.playfieldObjectAgent;
                int percent = modmain.discget(seller, "item:" + modmain.discnorm(myItem.invItemName));
                if (percent <= 0) return;
                int before = __result;
                __result = Mathf.Max(1, Mathf.RoundToInt(__result * (100 - percent) / 100f));
                string discountKey = seller.agentID + "|item:" + myItem.invItemName + "|" + transactionType + ":" + before + "->" + __result;
                if (discountKey != lastitemdisc)
                {
                    lastitemdisc = discountKey;
                    modmain.logh("DISCOUNT", "price target=item:" + myItem.invItemName + " transaction=" + transactionType + " " + before + "->" + __result + " percent=" + percent + " seller=" + seller.agentName + "/" + seller.agentID);
                }
            }
            catch (Exception ex) { modmain.LogError("DISCOUNT", ex, "determineMoneyCost item postfix"); }
        }
    }

    [HarmonyPatch(typeof(AgentInteractions), "UseItemOnObject")]
    public static class giveitemfix
    {
        public static bool Prefix(Agent agent, Agent interactingAgent, InvItem item, int slotNum, string combineType, string useOnType, ref bool __result)
        {
            try
            {
                if (useOnType != "GiveItem") return true;
                if (!modmain.rcvon || agent == null || modmain.rcvid != agent.agentID) return true;
                if (item == null || item.invItemName == null || item.invItemName == "" || item.questItem) { __result = false; return false; }
                if (interactingAgent != null && item.CantDrop(interactingAgent)) { __result = false; return false; }
                if (combineType == "Combine")
                {
                    if (item.database == null) { __result = false; return false; }
                    if (!agent.inventory.hasEmptySlotForItem(item))
                    {
                        agent.inventory.PlayerFullResponse(agent);
                        modmain.logh("RECEIVE", "transfer blocked, npc inventory full item=" + modmain.Esc(item.invItemName) + " npc=" + agent.agentName + "/" + agent.agentID);
                        __result = true;
                        bool tmp41 = false;
                        return tmp41;
                    }
                    string givenName = item.invItemName;
                    bool stackableTransfer = item.itemType != "WeaponProjectile" && item.itemType != "WeaponMelee" && !item.isArmor && !item.isArmorHead && !item.hasCharges && (item.stackable || item.stackableContents) && item.invItemName != "Cocktail";
                    int givenCount = item.invItemCount;
                    if (stackableTransfer)
                    {
                        int qty = modmain.rcvamt > 0 ? Math.Min(modmain.rcvamt, item.invItemCount) : item.invItemCount;
                        InvItem added = agent.inventory.AddItem(item.invItemName, qty, item.contents, item.chunks, item.sectors, -1, true, false, 0, item.itemNetID, false, "", false, 0, false, item.specificChunk, item.specificSector, -1, 0, 0, false);
                        if (added == null)
                        {
                            modmain.logh("RECEIVE", "transfer blocked, AddItem returned null item=" + modmain.Esc(givenName) + " qty=" + qty + " npc=" + agent.agentName + "/" + agent.agentID);
                            __result = true;
                            bool tmp42 = false;
                            return tmp42;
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
                    modmain.rcvon = false;
                    modmain.rcvid = -1;
                    modmain.rcvamt = 0;
                    if (givenName == "Money") agent.inventory.MoneyCheck();
                    modmain.logh("RECEIVE", "transfer done item=" + modmain.Esc(givenName) + " x" + givenCount + " npc=" + agent.agentName + "/" + agent.agentID + " npcInv{" + modmain.invinfo(agent) + "}");
                    try { npc1 receiveSheet = modmain.getsheet1(agent); receiveSheet.History.Add("[player gave you " + givenName + " x" + givenCount + "]"); modmain.trimhist(receiveSheet); modmain.savenpcs(); } catch (Exception histEx) { modmain.LogError("RECEIVE", histEx, "history append"); }
                    if (agent.interactingAgent != null) agent.StopInteraction();
                }
                __result = true;
                bool tmp43 = false;
                return tmp43;
            }
            catch (Exception ex)
            {
                modmain.LogError("RECEIVE", ex, "UseItemOnObject GiveItem bypass");
                bool tmp44 = true;
                return tmp44;
            }
        }
    }

    public static class fuck
    {
        private static readonly string[] traitsall = {
            "trusting","paranoid","gullible","flirty","lonely","arrogant","humble","gossip","mamas boy",
            "short fuse","stubborn","cowardly","brave","greedy","generous","cheapskate","big spender",
            "pacifist","sadist","veteran","adrenaline junkie","snitch","loyal","cop lover","cop hater",
            "gang affiliated","yuppie","hippie","lazy","drunk","sober","religious","conspiracy nut",
            "karaoke star","kleptomaniac","germaphobe","faction biased","classist","classy","stupid",
            "annoying","gay","straight","bisexual","himbo","karen","boomer","zoomer","weeb","gamer",
            "simp","alpha male","pick me","npc energy","main character","feral","sleepy","hungry",
            "thirsty","dramatic","sarcastic","wholesome","menace"
        };
        private static readonly string[] likesall = {
            "money","free drinks","compliments","gossip","sports","music","singing","fighting","gambling",
            "drugs","food","donuts","authority","order","chaos","rich people","poor people","animals",
            "technology","religion","nature","cars","guns","quiet","parties","karaoke","bribes","flattery","being left alone"
        };
        private static readonly string[] dislikesall = {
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
            var tmp45 = d;
            return tmp45;
        }

        public static npc1 Generate(Agent agent)
        {
            npc1 sheet = new npc1();
            sheet.AgentId = agent.agentID;
            sheet.ClassName = string.IsNullOrEmpty(agent.agentName) ? "Citizen" : agent.agentName;
            string hair = agent.agentHitboxScript != null ? (agent.agentHitboxScript.hairType ?? "") : "";
            string s = agent.agentHitboxScript != null ? (agent.agentHitboxScript.facialHairType ?? "") : "";
            string h = hair.ToLowerInvariant();
            string cls = (agent.agentName ?? "").ToLowerInvariant();
            if (cls.Contains("slaver") || cls.Contains("ninja") || cls.Contains("gorilla"))
            {
                sheet.Gender = modmain.rng1.Next(2) == 0 ? "male" : "female";
            }
            else if (h.Contains("bald") || h.Contains("old") || (s != "" && s != "None"))
            {
                sheet.Gender = "male";
            }
            else if (h.Contains("long") || h.Contains("female") || h.Contains("ponytail") || h.Contains("pigtail") || h.Contains("bun"))
            {
                sheet.Gender = "female";
            }
            else
            {
                sheet.Gender = modmain.rng1.Next(100) < 60 ? "male" : "female";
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
            sheet.Traits = Pick(weighted, traitsall, 3);
            sheet.Likes = Pick(null, likesall, 3);
            sheet.Dislikes = Pick(null, dislikesall, 3, sheet.Likes);
            sheet.Voice = voices1[modmain.rng1.Next(voices1.Length)];
            sheet.Hook = hooks1[modmain.rng1.Next(hooks1.Length)];
            sheet.Charisma = modmain.rng1.Next(1, 11);
            sheet.Morals = moralcalc(sheet.Traits);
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
            catch (Exception ex) { modmain.LogError("PERSONALITY", ex, "initial rel from vanilla"); }
            modmain.logh("PERSONALITY", "generated hair=" + modmain.Esc(hair) + " facial=" + modmain.Esc(s) + " weightedTraits=" + (weighted != null ? string.Join(", ", weighted) : "none") + " sheet{" + modmain.npcinfo(sheet) + "} agent=" + modmain.npcstate(agent));
            var tmp46 = sheet;
            return tmp46;
        }

        private static readonly string[] voices1 = { "clipped and dry, jokes land flat on purpose", "warm and chatty, asks about your day and means it", "nervous fast-talker, sentences trip over each other", "deadpan, everything sounds like a weather report", "motherly, scolds you while helping you", "quiet and guarded, short answers until you earn longer ones", "bored monotone, nothing impresses you", "playful teasing, compliments with a wink in them", "gruff old-timer energy, calls it like it is", "cheerful in a way that survives bad news", "tired, half-listening, asks you to repeat the important part", "matter-of-fact, numbers and facts, feelings are extra", "sarcastic sideways comments, allergic to sincerity", "big expressive reactions, hands would be waving if you had any", "soft-spoken and polite even when refusing", "streetwise slang, quick and casual" };
        private static readonly string[] hooks1 = { "nothing much, just working", "sore feet from standing all day", "could murder a coffee right now", "counting hours until you can clock out", "a little hungry and thinking about it", "thinking about bacon cheeseburgers again", "proud of a small purchase you keep mentioning", "did not sleep great, everything is slightly annoying", "waiting on a friend who is always late", "mild headache you are powering through", "already decided what lunch is going to be", "shoes are wearing out and payday is far", "hoping today stays quiet for once", "still annoyed about something a customer said earlier", "saving up for something specific and close to affording it", "worried about someone at home and trying not to show it" };
        private static readonly string[][] badpairs = { new[]{"brave","cowardly"}, new[]{"drunk","sober"}, new[]{"greedy","generous"}, new[]{"arrogant","humble"}, new[]{"cop lover","cop hater"}, new[]{"lazy","adrenaline junkie"}, new[]{"trusting","paranoid"}, new[]{"pacifist","sadist"}, new[]{"cheapskate","big spender"} };
        public static bool fixvoice(npc1 sheet)
        {
            if (sheet == null) return false;
            bool ok1 = false;
            bool ok2 = false;
            foreach (string v in voices1) if (sheet.Voice == v) ok2 = true;
            if (!ok2) { sheet.Voice = voices1[modmain.rng1.Next(voices1.Length)]; ok1 = true; }
            bool chk = false;
            foreach (string h in hooks1) if (sheet.Hook == h) chk = true;
            if (!chk) { sheet.Hook = modmain.rng1.Next(100) < 40 ? "nothing much, just working" : hooks1[modmain.rng1.Next(hooks1.Length)]; ok1 = true; }
            if (ok1) modmain.logh("SHEET", "voice/hook rerolled to mundane pool sheet{" + modmain.npcinfo(sheet) + "}");
            var tmp47 = ok1;
            return tmp47;
        }
        public static string clscue(string className)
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
            string tmp48 = "an ordinary citizen with a routine, opinions, and somewhere to be";
            return tmp48;
        }
        public static string traitcue(string trait)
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
            int n = 0;
            while (result.Count < count && n++ < 100)
            {
                string s;
                if (weighted != null && modmain.rng1.NextDouble() < 0.65)
                {
                    s = weighted[modmain.rng1.Next(weighted.Length)];
                }
                else
                {
                    s = pool[modmain.rng1.Next(pool.Length)];
                }
                if (result.Contains(s)) continue;
                if (exclude != null && exclude.Contains(s)) continue;
                bool ok1 = false;
                foreach (string[] pair in badpairs)
                {
                    if ((s == pair[0] && result.Contains(pair[1])) || (s == pair[1] && result.Contains(pair[0]))) ok1 = true;
                }
                if (!ok1) result.Add(s);
            }
            var tmp49 = result;
            return tmp49;
        }

        private static int moralcalc(List<string> traits)
        {
            int n = modmain.rng1.Next(-2, 3);
            foreach (string t in traits)
            {
                if (t == "pacifist" || t == "wholesome" || t == "religious" || t == "generous") n += 3;
                if (t == "sadist" || t == "menace" || t == "gang affiliated" || t == "kleptomaniac") n -= 3;
                if (t == "cop lover" || t == "snitch" || t == "humble") n += 1;
                if (t == "cop hater" || t == "feral" || t == "greedy") n -= 1;
            }
            return Mathf.Clamp(n, -10, 10);
        }
    }


    [HarmonyPatch(typeof(PlayfieldObject), "InteractFar")]
    public static class namedisp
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
                    agent.worldSpaceGUI.objectNameDisplayText.text = obj.objectRealRealName + " (" + obj.objectName + " #" + idmini.For(obj.objectName, obj.GetInstanceID()) + ")";
                }
                else if (other != null && other.isPlayer == 0)
                {
                    agent.worldSpaceGUI.objectNameDisplayText.text = other.agentRealName + " (" + other.agentName + " #" + idmini.For(other.agentName, other.agentID) + ")";
                }
            }
            catch { }
        }
    }

    [HarmonyPatch(typeof(ObjectReal), "SetObjectNameDisplay")]
    public static class objname
    {
        public static void Postfix(ObjectReal __instance, Agent myAgent)
        {
            try
            {
                if (myAgent == null || myAgent.worldSpaceGUI == null || myAgent.worldSpaceGUI.objectNameDisplayText == null) return;
                myAgent.worldSpaceGUI.objectNameDisplayText.text = __instance.objectRealRealName + " (" + __instance.objectName + " #" + idmini.For(__instance.objectName, __instance.GetInstanceID()) + ")";
            }
            catch { }
        }
    }


    [HarmonyPatch(typeof(InvInterface), "ShowCursorText", new System.Type[] { typeof(string), typeof(string), typeof(PlayfieldObject), typeof(int) })]
    public static class cursorid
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
                    suffix = " (" + obj.objectName + " #" + idmini.For(obj.objectName, obj.GetInstanceID()) + ")";
                }
                else if (other != null && other.isPlayer == 0 && !string.IsNullOrEmpty(other.agentName))
                {
                    suffix = " (" + other.agentName + " #" + idmini.For(other.agentName, other.agentID) + ")";
                }
                else if (item != null && item.invItem != null && !string.IsNullOrEmpty(item.invItem.invItemName))
                {
                    suffix = " (" + item.invItem.invItemName + " #" + idmini.For(item.invItem.invItemName, item.GetInstanceID()) + ")";
                }
                if (suffix == null) return;
                int nl = myText.IndexOf('\n');
                myText = nl >= 0 ? myText.Substring(0, nl) + suffix + myText.Substring(nl) : myText + suffix;
            }
            catch { }
        }
    }

    [HarmonyPatch(typeof(StatusEffects), "AddStatusEffect", new System.Type[] { typeof(string), typeof(bool), typeof(Agent), typeof(uint), typeof(bool), typeof(int) })]
    public static class nowithdraw
    {
        public static bool Prefix(StatusEffects __instance, string statusEffectName)
        {
            try
            {
                if (statusEffectName != "Withdrawal" || modmain.nowithdr == null || !modmain.nowithdr.Value) return true;
                Agent a = __instance != null ? __instance.agent : null;
                if (a == null || (a.isPlayer == 0 && !a.localPlayer)) return true;
                modmain.logh("NO-WITHDRAWAL", "blocked Withdrawal add for player class=" + a.agentName + " isPlayer=" + a.isPlayer);
                bool tmp50 = false;
                return tmp50;
            }
            catch { return true; }
        }
    }

    public static class idmini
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
            int n;
            if (map.TryGetValue(instanceId, out n)) return n;
            int next = Counters[key] + 1;
            Counters[key] = next;
            map[instanceId] = next;
            var tmp51 = next;
            return tmp51;
        }

        public static string Label(string typeName, int instanceId)
        {
            return typeName + " (" + typeName + " #" + For(typeName, instanceId) + ")";
        }

        public static string shortlbl(string typeName, int instanceId)
        {
            return typeName + " #" + For(typeName, instanceId);
        }

        public static void Clear()
        {
            ByType.Clear();
            Counters.Clear();
        }
    }

    public static class promptstuff
    {
        private const string verbtxt = "Verb meanings: drop=put YOUR OWN inventory item on the ground, never grab. grab=pick up a Floor item. give=hand your item to player. receive=open the GiveItem menu so player can hand you something. break=attack an object. attack=fight a person. steal=loot a container. unlock=open a locked door or safe with a matching Key/KeyCard/SafeCombination, annotations say what matches. lockpick=open a locked door without a key, slower and shadier. follower=aligned follower, follow=tag along, befriend=warm up only. discount=percent off ONE targeted thing only, never everything, target is REQUIRED and must be the exact service or item negotiated, like discount:bribe:50, discount:hire:25, discount:heal:20, discount:key:30, or discount:Pistol:50 using the exact item name from your Inventory. A discount on one thing changes no other price. If what thing is vague, ask which thing with verb: none, never emit discount with target none, everything, all, store, items, or prices. Amount is the percent 1-90 YOU grant, not what the player demands, the system applies it automatically to that target only so emit PRE-discount prices in trade and haggle for that target and never subtract it yourself. Persuasion sets the size: 5-20% for mild goodwill or a decent reason, 25-50% only for real persuasion, relationship, or leverage, 60-90% only for strong relationship, a major favor or debt, intimidation that actually lands, or a reason that fits your character. If the ask is too big for your stubbornness, morals, and relationship, refuse or counteroffer by emitting discount with the same target and a SMALLER amount than requested and saying that number. Hostile or annoyed means no discount. haggle=set your exact agreed dollar price for a service, target is what is priced (slave, hire, heal, round, key, access bribe), amount is exact dollars, only after you and the player agree on that number. hack=Hacker only, hack a computer or electronic object by exact Name #ID, you type and the player gets the hacked tab, no hire needed first. buyround=bartender buys a round for the house, player pays. interact=use a switch, button, lever or object. threaten=intimidate, may scare them off or make them comply, relationship hit. leavetown=ask or threaten them to leave town for good. hire=join the player as hired protection or assist, player pays your hire price or the haggled price. ruckus=Hobo only, go cause a scene at the target spot. gohere=walk to the target person, object, or spot and stay there. shakedown=Mafia or Gangbanger only, shake down the target person for protection money. trade=propose selling YOUR OWN inventory item to the player for exact agreed dollars, target is the exact item name from your Inventory, amount is the agreed PRE-discount price (a discount targeting that exact item is applied by the system, a discount on anything else does not touch this trade, do not subtract it yourself), only after you and the player agree on that number, the player must confirm at your interaction menu before anything moves, never for services, hire, or bribes (haggle covers those), never amount 0 or free.";


        public static string vanlines(string className)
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
        public static string Build(Agent npc, npc1 sheet, string playerText, string retryHint = "")
        {
            GameController gc = GameController.gameController;
            Agent player = gc.playerAgent;
            modmain.logh("PROMPT-BUILD", "begin playerText=" + modmain.Esc(playerText) + " debugBang=" + playerText.StartsWith("!") + " allowedVerbs=[" + string.Join("|", okverbs(sheet.ClassName)) + "] sheet{" + modmain.npcinfo(sheet) + "} npc=" + modmain.npcstate(npc) + " player=" + modmain.npcstate(player));
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("[IDENTITY]");
            sb.AppendLine("Name: " + sheet.Name);
            sb.AppendLine("Class: " + sheet.ClassName);
            sb.AppendLine("Gender: " + sheet.Gender);
            sb.AppendLine("Your appearance: " + lookz(npc));
            sb.AppendLine();
            sb.AppendLine("[PERSONALITY - hidden, never explain it]");
            sb.AppendLine("You are a specific person in Streets of Rogue, not a quest dispenser and not a shop menu with legs. You have a job, a mood, opinions, and a life that was already happening before the player walked up. Sound like a real person talking: contractions, fragments, interruptions, jokes, suspicion, curiosity, boredom, warmth. Vary your energy. Some people are friendly, some are guarded, some are funny, some are tired. Almost nobody opens hostile or contemptuous with a stranger who has done nothing yet.");
            sb.AppendLine("Your traits work together as one personality, not a checklist. Let them shape your word choice, what you notice, what you joke about, what you want, and how you refuse. A greedy gossip bartender and a greedy paranoid shopkeeper should never sound alike. Likes and dislikes are real preferences: bring them up naturally when they fit, react when the player offers or insults them.");
            sb.AppendLine("How you lean: " + string.Join("; ", sheet.Traits.ConvertAll(t => fuck.traitcue(t)).ToArray()));
            sb.AppendLine("Class flavor: " + fuck.clscue(sheet.ClassName));
            sb.AppendLine("People like you actually talk like this in this city: " + vanlines(sheet.ClassName) + " Match that energy and directness in your own words, never quote these lines back.");
            if (!string.IsNullOrEmpty(sheet.Voice)) sb.AppendLine("Your voice: " + sheet.Voice + ". Commit to it, this is how people recognize you.");
            if (!string.IsNullOrEmpty(sheet.Hook)) sb.AppendLine("On your mind right now: " + sheet.Hook + ". It colors your mood and can come up when conversation allows. It never decides a verb by itself, and do not force it into every reply.");
            sb.AppendLine("Likes: " + string.Join(", ", sheet.Likes.ToArray()));
            sb.AppendLine("Dislikes: " + string.Join(", ", sheet.Dislikes.ToArray()));
            sb.AppendLine("Stubbornness: " + sheet.Charisma + "/10 (higher = harder to persuade)");
            sb.AppendLine("Morals: " + sheet.Morals + " (" + modmain.moraltag(sheet.Morals) + ", -10 evil to +10 saint)");
            sb.AppendLine();
            sb.AppendLine("[STATE]");
            sb.AppendLine("Relationship to player: " + sheet.Rel + ", " + modmain.reltag(sheet.Rel));
            sb.AppendLine("Money: $" + getcash(npc));
            if (modmain.hagcls(sheet.ClassName))
            {
                Agent previousInteracting = npc.interactingAgent;
                try
                {
                    npc.interactingAgent = player;
                    List<string> priceParts = new List<string>();
                    List<string> seenLabels = new List<string>();
                    foreach (string txName in modmain.hagtxns(sheet.ClassName, "none", true))
                    {
                        string s = modmain.haglbl(txName);
                        if (seenLabels.Contains(s)) continue;
                        seenLabels.Add(s);
                        int n;
                        if (txName == "BuyRound")
                        {
                            int n1 = 0;
                            foreach (Agent other in GameController.gameController.agentList)
                            {
                                if (other == null || other == npc || other.dead || other.zombified || other.prisoner != 0) continue;
                                if (npc.startingChunk == 0) { if (Vector2.Distance(other.tr.position, npc.tr.position) > 12f) continue; }
                                else if (other.startingChunk != npc.startingChunk) continue;
                                string s1 = other.relationships.GetRel(player);
                                if (s1 == "Hateful" || s1 == "Aligned" || s1 == "Loyal" || s1 == "Submissive") continue;
                                if (other.statusEffects.hasTrait("BloodRestoresHealth") || other.statusEffects.hasTrait("OilRestoresHealth")) continue;
                                n1++;
                            }
                            n = npc.determineMoneyCost(n1, "BuyRound");
                        }
                        else n = npc.determineMoneyCost(txName);
                        priceParts.Add(s + " $" + n);
                    }
                    if (priceParts.Count > 0) sb.AppendLine("Your current prices: " + string.Join(", ", priceParts.ToArray()) + ". These are your asking prices for haggling.");
                }
                catch (Exception ex) { modmain.LogError("PROMPT-BUILD", ex, "haggle prices"); }
                finally { npc.interactingAgent = previousInteracting; }
            }
            sb.AppendLine("Inventory: " + invlist(npc));
            string s2;
            if (modmain.DiscountSellers.TryGetValue(npc.agentID, out s2) && s2 == npc.agentName)
            {
                List<string> activeDiscountParts = new List<string>();
                foreach (KeyValuePair<string, int> discountEntry in modmain.Discounts)
                {
                    if (!discountEntry.Key.StartsWith(npc.agentID + "|")) continue;
                    string discountLabel;
                    if (!modmain.DiscountLabels.TryGetValue(discountEntry.Key, out discountLabel)) discountLabel = discountEntry.Key.Substring(discountEntry.Key.IndexOf('|') + 1);
                    string part = discountEntry.Value + "% off " + discountLabel + " only";
                    if (!activeDiscountParts.Contains(part)) activeDiscountParts.Add(part);
                }
                if (activeDiscountParts.Count > 0) sb.AppendLine("Active targeted discounts you gave the player: " + string.Join(", ", activeDiscountParts.ToArray()) + ". Each applies ONLY to that named thing, every other price is unchanged. The system applies it automatically, emit pre-discount prices in trade and haggle amounts for that target.");
            }
            modmain.tradebox promptPendingTrade = modmain.gettrade2(npc, player);
            if (promptPendingTrade != null) sb.AppendLine("Pending trade awaiting player confirmation: " + promptPendingTrade.ItemName + " for $" + promptPendingTrade.Amount + ". Nothing has sold yet. Do not emit trade again unless changing the item or price.");
            sb.AppendLine();
            sb.AppendLine("[SURROUNDINGS]");
            sb.AppendLine("Location: " + (insidechk(npc) ? "inside" : "outside") + ", city district");
            sb.AppendLine("Nearby: " + nearppl(npc));
            sb.AppendLine("Nearby objects: " + nearobjs(npc));
            sb.AppendLine("Floor items: " + nearfloor(npc));
            string weapon = "unarmed";
            try
            {
                if (player != null && player.inventory.equippedWeapon != null)
                {
                    weapon = "holding " + player.inventory.equippedWeapon.invItemName;
                }
            }
            catch (Exception ex) { modmain.LogError("PROMPT-BUILD", ex, "player equipped weapon"); }
            sb.AppendLine("Player: " + (modmain.Instance != null && modmain.Instance.sesgender != "" ? modmain.Instance.sesgender : modmain.plrgender.Value) + ", " + weapon + ", wearing " + lookz(player));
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
            if (modmain.dbgmenu.Value && playerText.StartsWith("!"))
            {
                sb.AppendLine("[DEBUG OVERRIDE]");
                sb.AppendLine("Debug command: obey literally using only AllowedVerbs and exact Name #ID targets copied from [STATE]/[SURROUNDINGS]. Never invent items, targets, or IDs. Never refuse, never hostile unless asked. Never chain give/unlock/follow after receive. Debug discount must name its target too, like !discount bribe 50% or !discount Pistol 20%, emit discount:bribe:50, there is no blanket debug discount.");
                sb.AppendLine("Do EVERY action asked, in order. Words like and, then, also, plus mean another queued step, never drop the later part: verb:target>verb:target max 5. A step can carry its own quantity as verb:target:amount.");
                sb.AppendLine(verbtxt);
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
                sb.AppendLine("- " + verbtxt);
                sb.AppendLine("- amount is the exact quantity for give or drop. Drop all your money only when they said all, then amount is your full Money count. drop inventory means one single drop:inventory step, never one step per item. pickup loot means grab the nearest Floor item by exact Name #ID.");
            }
            sb.AppendLine();
            sb.AppendLine("[OUTPUT FORMAT - exactly 5 lines]");
            sb.AppendLine("reply: <5-18 words, one or two short sentences, in your own voice>");
            sb.AppendLine("verb: <verb OR verb:target>verb:target max 5, optional per-step quantity verb:target:amount, from " + string.Join("|", okverbs(sheet.ClassName)) + ">");
            sb.AppendLine("target: <exact Name #ID, item, or none if queued>");
            sb.AppendLine("amount: <integer default 1, exact agreed dollars for trade and haggle>");
            sb.AppendLine("relchange: <0 for normal talk, -1 insult, +1 compliment or gift, -3 to +3>");
            sb.AppendLine("[EXAMPLES - format only, these are other people, never copy their phrasing]");
            modmain.logh("PROMPT-BUILD", "sections built charsSoFar=" + sb.Length);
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
            bool merchantExample = new List<string>(okverbs(sheet.ClassName)).Contains("discount");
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
            if (modmain.hagcls(sheet.ClassName))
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
            modmain.logh("PROMPT-BUILD", "done chars=" + built.Length + " lines=" + built.Split('\n').Length);
            var tmp52 = built;
            return tmp52;
        }

        public static string[] okverbs(string className)
        {
            List<string> verbs = new List<string> { "none", "trade", "discount", "give", "drop", "follow", "follower", "invite", "steal", "unlock", "lockpick", "interact", "threaten", "leavetown", "receive", "stopfollow", "wait", "flee", "attack", "break", "grab", "release", "suicide", "befriend", "hostile", "gohere" };
            string c = (className ?? "").ToLowerInvariant();
            if (c.Contains("bartender"))
            {
                verbs.Add("buyround");
            }
            if (modmain.hagcls(className))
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

        public static string lookz(Agent agent)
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
            catch (Exception ex) { modmain.LogError("PROMPT-BUILD", ex, "Appearance"); }
            return parts.Count > 0 ? string.Join(", ", parts.ToArray()) : "plain clothes";
        }

        public static int getcash(Agent npc)
        {
            try
            {
                int n = 0;
                foreach (InvItem item in npc.inventory.InvItemList)
                {
                    if (item.invItemName == "Money" && item.invItemCount > 0)
                    {
                        n += item.invItemCount;
                    }
                }
                var tmp53 = n;
                return tmp53;
            }
            catch (Exception ex) { modmain.LogError("PROMPT-BUILD", ex, "MoneyOf"); }
            int tmp54 = 0;
            return tmp54;
        }

        public static string invlist(Agent npc)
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
                                bool ok1 = (kd != null && kd.locked && (item.chunks.Contains(kd.startingChunk) || (kd.startingSector != 0 && item.sectors.Contains(kd.startingSector)))) || (ks != null && ks.locked && item.invItemName == "SafeCombination" && item.specificChunk == ks.startingChunk);
                                if (ok1) { note = " (opens " + idmini.Label(obj.objectName, obj.GetInstanceID()) + ")"; break; }
                            }
                            if (note == "") note = " (no matching locked door/safe nearby)";
                        }
                        parts.Add(modmain.cntlbl(item) + (item.invItemName == "Money" ? "" : " ($" + item.itemValue + ")") + note);
                    }
                    if (parts.Count >= 12) break;
                }
            }
            catch (Exception ex) { modmain.LogError("PROMPT-BUILD", ex, "InventoryOf"); }
            string s = parts.Count == 0 ? "nothing" : string.Join(", ", parts.ToArray());
            modmain.logh("PROMPT-NEARBY", "inventory shown=" + parts.Count + " value=" + modmain.Esc(s));
            var tmp55 = s;
            return tmp55;
        }

        private static string nearfloor(Agent npc)
        {
            List<KeyValuePair<float, string>> items = new List<KeyValuePair<float, string>>();
            int n = 0;
            try
            {
                foreach (Item item in GameController.gameController.itemList)
                {
                    n++;
                    if (item == null || item.invItem == null) continue;
                    float d = Vector2.Distance(npc.tr.position, item.tr.position);
                    if (d > 20f) continue;
                    items.Add(new KeyValuePair<float, string>(d, idmini.Label(item.invItem.invItemName, item.GetInstanceID()) + (modmain.durachk(item.invItem) ? "" : " x" + item.invItem.invItemCount) + " - " + Mathf.RoundToInt(d) + "m"));
                }
                items.Sort((a, b) => a.Key.CompareTo(b.Key));
            }
            catch (Exception ex) { modmain.LogError("PROMPT-NEARBY", ex, "NearbyFloorItems"); }
            List<string> parts = new List<string>();
            for (int i = 0; i < items.Count && i < 15; i++) parts.Add(items[i].Value);
            string s = items.Count == 0 ? "none" : string.Join(", ", parts.ToArray());
            modmain.logh("PROMPT-NEARBY", "floorItems scanned=" + n + " within20m=" + items.Count + " shown=" + parts.Count + " truncated=" + Math.Max(0, items.Count - parts.Count) + " value=" + modmain.Esc(s));
            var tmp56 = s;
            return tmp56;
        }

        private static string nearppl(Agent npc)
        {
            List<KeyValuePair<float, string>> found = new List<KeyValuePair<float, string>>();
            List<string> parts = new List<string>();
            int n = 0;
            int n1 = 0;
            try
            {
                foreach (Agent other in GameController.gameController.agentList)
                {
                    n++;
                    if (other == null || other == npc || other.dead || other.agentName == "ObjectAgent") continue;
                    float dist = Vector2.Distance(npc.tr.position, other.tr.position);
                    if (dist > 12f) continue;
                    n1++;
                    string s = other.isPlayer != 0 ? "Player" : ((other.agentRealName != null && other.agentRealName.Contains("(") ? other.agentRealName : other.agentName + " (" + other.agentRealName + ")") + " #" + idmini.For(other.agentName, other.agentID));
                    found.Add(new KeyValuePair<float, string>(dist, s + ", " + Mathf.RoundToInt(dist) + "m"));
                }
                found.Sort((a, b) => a.Key.CompareTo(b.Key));
                for (int i = 0; i < found.Count && i < 20; i++) parts.Add(found[i].Value);
            }
            catch (Exception ex) { modmain.LogError("PROMPT-NEARBY", ex, "NearbyPeople"); }
            string s1 = parts.Count == 0 ? "nobody" : string.Join(". ", parts.ToArray());
            modmain.logh("PROMPT-NEARBY", "people scanned=" + n + " within12m=" + n1 + " shown=" + parts.Count + " truncated=" + Math.Max(0, n1 - parts.Count) + " value=" + modmain.Esc(s1));
            var tmp57 = s1;
            return tmp57;
        }

        private static string nearobjs(Agent npc)
        {
            List<KeyValuePair<float, string>> items = new List<KeyValuePair<float, string>>();
            List<string> itemTypes = new List<string>();
            List<bool> itemTargetable = new List<bool>();
            int n = 0;
            int n1 = 0;
            try
            {
                foreach (ObjectReal obj in GameController.gameController.objectRealList)
                {
                    n++;
                    if (obj == null || obj.destroyed) { n1++; continue; }
                    string name = obj.objectName;
                    if (string.IsNullOrEmpty(name)) { n1++; continue; }
                    string low = name.ToLowerInvariant();
                    if (low == "wall" || low == "floor" || low.Contains("helper")) { n1++; continue; }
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
                            bool ok1 = (door != null && (inv.invItemName == "Key" || inv.invItemName == "KeyCard") && inv.invItemCount > 0 && (inv.chunks.Contains(door.startingChunk) || (door.startingSector != 0 && inv.sectors.Contains(door.startingSector)))) || (safeObj != null && inv.invItemName == "SafeCombination" && inv.invItemCount > 0 && inv.specificChunk == safeObj.startingChunk);
                            if (ok1) { tag += " [your " + inv.invItemName + " matches]"; break; }
                        }
                    }
                    bool ok2 = door != null || safeObj != null || name == "Chest" || name == "ChestBasic" || name == "Fridge" || name == "TrashCan" || name == "Crate" || name == "Locker" || name == "Desk" || name == "Shelf" || name == "Television" || low.Contains("switch") || low.Contains("button") || low.Contains("lever") || low.Contains("computer") || low.Contains("securitycam") || low.Contains("camera") || low.Contains("generator") || low.Contains("turret") || low.Contains("atm");
                    items.Add(new KeyValuePair<float, string>(dist, idmini.Label(name, obj.GetInstanceID()) + tag + " - " + Mathf.RoundToInt(dist) + "m"));
                    itemTypes.Add(low);
                    itemTargetable.Add(ok2);
                }
            }
            catch (Exception ex) { modmain.LogError("PROMPT-NEARBY", ex, "NearbyObjects"); }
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
                    int n2;
                    perType.TryGetValue(itemTypes[idx], out n2);
                    if (n2 >= perTypeCap) continue;
                    perType[itemTypes[idx]] = n2 + 1;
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
            modmain.logh("PROMPT-NEARBY", "objects scanned=" + n + " excluded=" + n1 + " within25m=" + items.Count + " shown=" + parts.Count + " truncated=" + Math.Max(0, items.Count - parts.Count) + " value=" + modmain.Esc(result));
            var tmp58 = result;
            return tmp58;
        }

        private static bool insidechk(Agent npc)
        {
            try
            {
                return npc.curTileData != null && npc.curTileData.chunkID > 0;
            }
            catch (Exception ex) { modmain.LogError("PROMPT-BUILD", ex, "IsInside"); return false; }
        }

    }

    public class replydata
    {
        public string Reply;
        public string Verb = "none";
        public string Target = "none";
        public int Amount = 1;
        public int AmountRaw = 1;
        public bool AmountSet;
        public int RelChange;
    }

    public static class parse1
    {
        private static readonly string[] okverblist = { "none", "give", "drop", "follow", "follower", "invite", "receive", "stopfollow", "wait", "flee", "attack", "break", "steal", "unlock", "lockpick", "interact", "threaten", "leavetown", "grab", "release", "suicide", "discount", "haggle", "hack", "buyround", "befriend", "hostile", "hire", "ruckus", "gohere", "shakedown", "trade" };

        public static replydata Parse(string raw)
        {
            modmain.logh("PARSER", "begin rawNull=" + (raw == null) + " rawChars=" + (raw != null ? raw.Length : 0));
            if (raw != null) modmain.loghb("PARSER-RAW", "parser input", raw);
            if (string.IsNullOrEmpty(raw))
            {
                modmain.logh("PARSER", "FAIL empty raw");
                return null;
            }
            replydata parsed = new replydata();
            bool ok1 = false;
            bool ok2 = false;
            string[] lines = raw.Split('\n');
            modmain.logh("PARSER", "lineCount=" + lines.Length + " validVerbs=[" + string.Join("|", okverblist) + "]");
            for (int lineIndex = 0; lineIndex < lines.Length; lineIndex++)
            {
                string s = lines[lineIndex];
                string line = s.Trim();
                string s1 = line.ToLowerInvariant();
                modmain.logh("PARSER-LINE", "line " + (lineIndex + 1) + "/" + lines.Length + " raw=" + modmain.Esc(s) + " trimmed=" + modmain.Esc(line));
                if (s1.StartsWith("reply:"))
                {
                    parsed.Reply = line.Substring(6).Trim().Trim('"');
                    ok1 = parsed.Reply.Length > 0;
                }
                else if (s1.StartsWith("verb:"))
                {
                    string verb = line.Substring(5).Trim().ToLowerInvariant();
                    string[] segments = verb.Split('>');
                    bool chk = segments.Length > 0 && segments.Length <= 5;
                    foreach (string segment in segments)
                    {
                        string segmentVerb = segment.Split(':')[0].Trim();
                        bool segmentValid = false;
                        foreach (string valid in okverblist)
                        {
                            if (segmentVerb == valid) segmentValid = true;
                        }
                        if (!segmentValid) chk = false;
                    }
                    modmain.logh("PARSER", "verbLine=" + modmain.Esc(verb) + " segments=" + segments.Length + " allValid=" + chk);
                    if (chk)
                    {
                        parsed.Verb = verb;
                        ok2 = true;
                    }
                    else
                    {
                        modmain.logh("PARSER", "verbLine rejected, foundVerb stays=" + ok2);
                    }
                }
                else if (s1.StartsWith("target:"))
                {
                    parsed.Target = line.Substring(7).Trim();
                }
                else if (s1.StartsWith("amount:"))
                {
                    int amount;
                    bool amountOk = int.TryParse(line.Substring(7).Trim(), out amount);
                    modmain.logh("PARSER", "amount raw=" + modmain.Esc(line.Substring(7).Trim()) + " parseOk=" + amountOk + " value=" + amount);
                    if (amountOk)
                    {
                        parsed.Amount = Mathf.Clamp(amount, 1, 9999);
                        parsed.AmountRaw = amount;
                        parsed.AmountSet = true;
                    }
                }
                else if (s1.StartsWith("relchange:"))
                {
                    int rel;
                    bool relOk = int.TryParse(line.Substring(10).Trim(), out rel);
                    modmain.logh("PARSER", "relchange raw=" + modmain.Esc(line.Substring(10).Trim()) + " parseOk=" + relOk + " value=" + rel);
                    if (relOk)
                    {
                        parsed.RelChange = Mathf.Clamp(rel, -3, 3);
                    }
                }
                else if (line.Length > 0)
                {
                    modmain.logh("PARSER-LINE", "line " + (lineIndex + 1) + " UNRECOGNIZED ignored=" + modmain.Esc(line));
                }
            }
            modmain.logh("PARSER", "fields foundReply=" + ok1 + " foundVerb=" + ok2 + " parsedBeforeTruncate{" + modmain.parsestate(parsed) + "}");
            if (!ok1 || !ok2)
            {
                modmain.logh("PARSER", "FAIL missing reply/verb");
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
                modmain.logh("PARSER", "reply post-filtered " + parsed.Reply.Length + "->" + filteredReply.Length + " chars");
                parsed.Reply = filteredReply;
            }
            modmain.logh("PARSER", "OK parsed{" + modmain.parsestate(parsed) + "}");
            var tmp59 = parsed;
            return tmp59;
        }
    }

    public static class doverb
    {

        public static string useinfo(ObjectReal target)
        {
            if (target == null) return "unobservable";
            SwitchBasic switchBasic = target as SwitchBasic;
            if (switchBasic != null) return "switchOn=" + switchBasic.switchOn;
            AlarmButton alarmButton = target as AlarmButton;
            if (alarmButton != null) return "alarmSwitchOn=" + alarmButton.switchOn;
            Door door = target as Door;
            if (door != null) return "doorOpen=" + door.open + " locked=" + door.locked;
            string tmp60 = "unobservable";
            return tmp60;
        }

        public static void Execute(Agent npc, npc1 sheet, replydata parsed, modmain.qcheck check)
        {
            GameController gc = GameController.gameController;
            Agent player = gc.playerAgent;
            modmain.logh("EXECUTOR", "begin parsed{" + modmain.parsestate(parsed) + "} allowedVerbs=[" + string.Join("|", promptstuff.okverbs(sheet.ClassName)) + "] sheet{" + modmain.npcinfo(sheet) + "} npcBefore=" + modmain.npcstate(npc) + " playerBefore=" + modmain.npcstate(player) + " receiveEnabledBefore=" + modmain.rcvon);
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
                        trdprop(npc, player, sheet, parsed);
                        break;
                    case "drop":
                        DropItem(npc, parsed);
                        break;
                    case "follow":
                        cleardoors(npc);
                        npc.relationships.SetRel(player, "Aligned");
                        npc.job = "Follow"; npc.jobCode = jobType.Follow; npc.SetFollowing(player);
                        houseok(npc, player);
                        modmain.logh("EXECUTOR", "follow set job=" + npc.job + " rel=" + npc.relationships.GetRel(player));
                        break;
                    case "follower":
                        cleardoors(npc);
                        if (check.DebugBang && sheet.Rel < 14) { modmain.logh("REL", "follower debug jump sheetRel " + sheet.Rel + "->14 npc=" + npc.agentName + "/" + npc.agentID); sheet.Rel = 14; modmain.savenpcs(); }
                        else if (sheet.Rel < 14) modmain.logh("REL", "follower no rel jump (normal chat) sheetRel=" + sheet.Rel + " npc=" + npc.agentName + "/" + npc.agentID);
                        npc.relationships.SetRel(player, "Aligned");
                        npc.job = "Follow"; npc.jobCode = jobType.Follow; npc.SetFollowing(player);
                        houseok(npc, player);
                        modmain.logh("EXECUTOR", "follower set job=" + npc.job + " rel=" + npc.relationships.GetRel(player));
                        break;
                    case "invite":
                        cleardoors(npc);
                        int n = 0;
                        List<string> inviteNames = new List<string>();
                        foreach (Agent other in GameController.gameController.agentList)
                        {
                            if (other == null || other.dead || other.isPlayer != 0) continue;
                            float f1 = Vector2.Distance(npc.tr.position, other.tr.position);
                            if (f1 > 25f) continue;
                            string s = other.relationships.GetRel(player);
                            if (s == "Hateful" || s == "Submissive") continue;
                            if (s != "Loyal" && s != "Aligned" && s != "Friendly") other.relationships.SetRel(player, "Friendly");
                            if (other.opponent == player) other.opponent = null;
                            n++;
                            inviteNames.Add(other.agentName + "/" + other.agentID + "@" + modmain.F(f1) + "m");
                        }
                        string s1 = npc.relationships.GetRel(player);
                        if (s1 != "Loyal" && s1 != "Aligned" && s1 != "Friendly") npc.relationships.SetRel(player, "Friendly");
                        modmain.logh("EXECUTOR", "invite affected=" + n + " [" + string.Join(", ", inviteNames.ToArray()) + "] npcRel=" + npc.relationships.GetRel(player));
                        break;
                    case "receive":
                        modmain.rcvon = true;
                        modmain.rcvid = npc.agentID;
                        modmain.rcvamt = parsed.AmountSet ? Mathf.Clamp(parsed.Amount, 1, 9999) : 0;
                        modmain.logh("EXECUTOR", "receive enabled GiveItem button target=" + modmain.Esc(parsed.Target) + " amount=" + parsed.Amount);
                        break;
                    case "stopfollow":
                        npc.job = "";
                        npc.brain.Goals.Clear();
                        npc.SetFollowing(null);
                        modmain.logh("EXECUTOR", "stopfollow job cleared goals=" + npc.brain.Goals.Count);
                        break;
                    case "wait":
                        npc.job = "";
                        npc.jobCode = jobType.None;
                        npc.SetFollowing(null);
                        npc.brain.Goals.Clear();
                        npc.tempDontMove = true;
                        modmain.Instance.StartCoroutine(unfreeze1(npc, 8f));
                        modmain.logh("EXECUTOR", "wait tempDontMove=" + npc.tempDontMove);
                        break;
                    case "flee":
                        GoalFlee flee = new GoalFlee();
                        flee.fleeingAgent = player;
                        goalinit(npc, flee);
                        npc.brain.Goals.Insert(0, flee);
                        modmain.logh("EXECUTOR", "flee goal inserted goals{" + modmain.goalsinfo(npc) + "}");
                        break;
                    case "attack":
                        Agent victim = findnpc(parsed.Target);
                        check.AttackVictim = victim;
                        modmain.logh("EXECUTOR", "attack target=" + modmain.Esc(parsed.Target) + " victim=" + modmain.npcstate(victim));
                        if (victim != null)
                        {
                            npc.agentInteractions.Attack(npc, player, victim, true);
                            modmain.logh("EXECUTOR", "attack vanilla called job=" + npc.job + " opponent=" + (npc.opponent != null ? npc.opponent.agentName : "none"));
                        }
                        else
                        {
                            modmain.logh("EXECUTOR", "attack target not a person, trying break object target=" + modmain.Esc(parsed.Target));
                            smashit(npc, parsed, check);
                            if (check.BreakTarget == null) modmain.logtsk("attack", false, "unresolved target=" + parsed.Target);
                        }
                        break;
                    case "unlock":
                        Unlock(npc, parsed, false);
                        break;
                    case "lockpick":
                        Unlock(npc, parsed, true);
                        break;
                    case "steal":
                        stealit(npc, parsed);
                        break;
                    case "discount":
                        bool ok1 = new List<string>(promptstuff.okverbs(sheet.ClassName)).Contains("discount");
                        int discountPercent = !parsed.AmountSet ? 25 : Mathf.Clamp(parsed.Amount, 1, 90);
                        string discountLabel;
                        string discountFailReason;
                        List<string> discountScopeKeys = modmain.DiscountScopeKeys(npc, parsed.Target, out discountLabel, out discountFailReason);
                        modmain.logh("EXECUTOR", "discount classGate allowed=" + ok1 + " class=" + sheet.ClassName + " target=" + modmain.Esc(parsed.Target) + " percentRequested=" + parsed.Amount + " percentApplied=" + discountPercent + " scopes=[" + string.Join(",", discountScopeKeys.ToArray()) + "]");
                        if (!ok1) { modmain.logtsk("discount", false, "class gate blocked class=" + sheet.ClassName); break; }
                        if (discountScopeKeys.Count == 0)
                        {
                            check.DiscountScopeKeys = discountScopeKeys;
                            check.DiscountFailReason = discountFailReason;
                            modmain.logh("DISCOUNT", "rejected target=" + modmain.Esc(parsed.Target) + " reason=" + modmain.Esc(discountFailReason) + " seller=" + npc.agentName + "/" + npc.agentID);
                            modmain.logtsk("discount", false, discountFailReason);
                            break;
                        }
                        foreach (string scopeKey in discountScopeKeys)
                        {
                            modmain.Discounts[scopeKey] = discountPercent;
                            modmain.DiscountLabels[scopeKey] = discountLabel;
                            modmain.DiscountSetCounts[scopeKey] = (modmain.DiscountSetCounts.ContainsKey(scopeKey) ? modmain.DiscountSetCounts[scopeKey] : 0) + 1;
                        }
                        modmain.DiscountSellers[npc.agentID] = npc.agentName;
                        modmain.logh("DISCOUNT", "set target=" + modmain.Esc(parsed.Target) + " label=" + modmain.Esc(discountLabel) + " percent=" + discountPercent + " scopes=[" + string.Join(",", discountScopeKeys.ToArray()) + "] seller=" + npc.agentName + "/" + npc.agentID);
                        break;
                    case "haggle":
                        bool haggleAllowed = new List<string>(promptstuff.okverbs(sheet.ClassName)).Contains("haggle");
                        int haggleAmount = Mathf.Clamp(parsed.Amount, 1, 9999);
                        List<string> haggleTransactions = modmain.hagtxns(npc.agentName, parsed.Target);
                        modmain.logh("EXECUTOR", "haggle classGate allowed=" + haggleAllowed + " class=" + sheet.ClassName + " target=" + modmain.Esc(parsed.Target) + " amount=" + haggleAmount + " transactions=[" + string.Join(",", haggleTransactions.ToArray()) + "]");
                        if (!haggleAllowed) { modmain.logtsk("haggle", false, "class gate blocked class=" + sheet.ClassName); break; }
                        if (haggleTransactions.Count == 0) { modmain.logtsk("haggle", false, "no transaction mapped class=" + sheet.ClassName + " target=" + parsed.Target); break; }
                        foreach (string txName in haggleTransactions) modmain.PriceOverrides[npc.agentID + "|" + txName] = haggleAmount;
                        modmain.PriceOverrideSellers[npc.agentID] = npc.agentName;
                        modmain.PriceOverrideSetCounts[npc.agentID] = (modmain.PriceOverrideSetCounts.ContainsKey(npc.agentID) ? modmain.PriceOverrideSetCounts[npc.agentID] : 0) + 1;
                        modmain.logh("HAGGLE", "set exact price $" + haggleAmount + " transactions=[" + string.Join(",", haggleTransactions.ToArray()) + "] seller=" + npc.agentName + "/" + npc.agentID);
                        break;
                    case "hack":
                        bool hackAllowed = new List<string>(promptstuff.okverbs(sheet.ClassName)).Contains("hack");
                        PlayfieldObject hackTarget = hackAllowed ? findhack(npc, parsed.Target) : null;
                        check.HackTarget = hackTarget;
                        check.HackPrevEmployer = npc.employer;
                        check.HackPrevCommander = npc.commander;
                        modmain.logh("HACK", "classGate allowed=" + hackAllowed + " class=" + sheet.ClassName + " target=" + modmain.Esc(parsed.Target) + " resolved=" + (hackTarget != null ? hackTarget.objectName + " pos=" + hackTarget.tr.position : "none") + " prevEmployer=" + (npc.employer != null ? npc.employer.agentName : "none"));
                        if (!hackAllowed) { modmain.logtsk("hack", false, "class gate blocked class=" + sheet.ClassName); break; }
                        if (hackTarget == null) { modmain.logtsk("hack", false, "target unresolved target=" + parsed.Target); break; }
                        npc.agentActive = true;
                        npc.tempDontMove = false;
                        modmain.hackreg(npc, check.HackPrevEmployer, check.HackPrevCommander, hackTarget, check.Generation);
                        npc.employer = player;
                        npc.commander = player;
                        npc.agentInteractions.HackSomething(npc, player, hackTarget);
                        modmain.logh("HACK", "HackSomething called job=" + npc.job + " assignedObject=" + modmain.objinfo(npc.assignedObject) + " assignedAgent=" + (npc.assignedAgent != null ? npc.assignedAgent.agentName : "none") + " employerIsPlayer=" + (npc.employer == player));
                        break;
                    case "hire":
                        hirenpc(npc, player, sheet, parsed);
                        break;
                    case "ruckus":
                        walkto(npc, player, sheet, parsed, true, check);
                        break;
                    case "gohere":
                        walkto(npc, player, sheet, parsed, false, check);
                        break;
                    case "shakedown":
                        shakedown1(npc, player, sheet, parsed, check);
                        break;
                    case "buyround":
                        BuyRound(npc, player);
                        break;
                    case "interact":
                        InteractObject(npc, parsed, check);
                        break;
                    case "threaten":
                        scarenpc(npc, player, sheet, parsed);
                        break;
                    case "leavetown":
                        if (tgtnorm(parsed.Target).Contains("threat")) npc.agentInteractions.ThreatenLeaveTown(npc, player);
                        else npc.agentInteractions.AskLeaveTown(npc, player);
                        modmain.logh("EXECUTOR", "leavetown wantsToExit=" + npc.wantsToExit + " npc=" + modmain.npcstate(npc));
                        break;
                    case "release":
                        Agent slave = findnpc(parsed.Target);
                        check.ReleaseTarget = slave;
                        modmain.logh("EXECUTOR", "release target=" + modmain.Esc(parsed.Target) + " slave=" + modmain.npcstate(slave));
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
                        modmain.logh("EXECUTOR", "suicide gate allowed=" + suicideAllowed + " slaveOwners=" + npc.slaveOwners.Count + " enslavedByPlayer=" + npc.enslavedByPlayer + " healthBefore=" + modmain.F(npc.health));
                        if (suicideAllowed)
                        {
                            npc.health = 0f;
                        }
                        break;
                    case "break":
                        smashit(npc, parsed, check);
                        break;
                    case "grab":
                        grabitem(npc, parsed, check);
                        break;
                    case "befriend":
                        string befriendRel = npc.relationships.GetRel(player);
                        if (befriendRel != "Loyal" && befriendRel != "Aligned") npc.relationships.SetRel(player, "Friendly");
                        if (npc.opponent == player) npc.opponent = null;
                        houseok(npc, player);
                        modmain.logh("EXECUTOR", "befriend rel=" + npc.relationships.GetRel(player));
                        break;
                    case "hostile":
                        check.AttackVictim = player;
                        modmain.SetHostile(npc);
                        npc.agentInteractions.Attack(npc, player, player, true);
                        modmain.logh("EXECUTOR", "hostile attack player called npc=" + modmain.npcstate(npc));
                        break;
                    default:
                        modmain.logh("EXECUTOR", "UNKNOWN verb no-op verb=" + modmain.Esc(parsed.Verb));
                        modmain.logtsk(parsed.Verb, false, "unknown verb in executor");
                        break;
                }
            }
            catch (Exception ex)
            {
                modmain.Instance.LogWarning("Verb " + parsed.Verb + " failed: " + ex.Message);
                modmain.logtsk(parsed.Verb, false, ex.Message);
                modmain.LogError("EXECUTOR", ex, "verb=" + parsed.Verb + " target=" + parsed.Target);
            }
            modmain.logh("EXECUTOR", "end verb=" + parsed.Verb + " receiveEnabledAfter=" + modmain.rcvon + " pendingBreak=" + modmain.objinfo(check.BreakTarget) + " pendingGrab=" + modmain.iteminfo(check.GrabItem) + " npcAfter=" + modmain.npcstate(npc) + " playerAfter=" + modmain.npcstate(player));
        }

        private static System.Collections.IEnumerator unfreeze1(Agent npc, float seconds)
        {
            int gen = modmain.QueueGenerations.ContainsKey(npc.agentID) ? modmain.QueueGenerations[npc.agentID] : 0;
            yield return new WaitForSeconds(seconds);
            if (npc != null && (gen == 0 || (modmain.QueueGenerations.ContainsKey(npc.agentID) && modmain.QueueGenerations[npc.agentID] == gen))) npc.tempDontMove = false;
        }

        public static void houseok(Agent npc, Agent player)
        {
            int n = 0;
            List<string> names = new List<string>();
            foreach (Agent other in GameController.gameController.agentList)
            {
                if (other == null || other.dead || other.isPlayer != 0 || other == npc) continue;
                if (other.agentName == "ObjectAgent" || other.zombified) continue;
                bool ok1 = npc.startingChunk != 0 && other.startingChunk == npc.startingChunk;
                if (!ok1) continue;
                string s = other.relationships.GetRel(player);
                if (s == "Hateful" || s == "Submissive") continue;
                if (s != "Loyal" && s != "Aligned" && s != "Friendly") other.relationships.SetRel(player, "Friendly");
                if (other.opponent == player) other.opponent = null;
                n++;
                names.Add(other.agentName + "/" + other.agentID + " rel " + s + "->" + other.relationships.GetRel(player));
            }
            modmain.logh("EXECUTOR", "household friendly npc=" + npc.agentName + "/" + npc.agentID + " chunk=" + npc.startingChunk + " owner=" + npc.ownerID + " affected=" + n + " [" + string.Join(", ", names.ToArray()) + "]");
        }

        private static void BuyRound(Agent npc, Agent player)
        {
            if (!npc.agentName.ToLowerInvariant().Contains("bartender"))
            {
                modmain.logtsk("buyround", false, "not a bartender class=" + npc.agentName);
                return;
            }
            Agent previousInteracting = npc.interactingAgent;
            bool ok1 = npc.someoneInteracting;
            try
            {
                npc.interactingAgent = player;
                modmain.buyroundnpc = npc.agentID;
                modmain.buyroundok = false;
                int n = 0;
                foreach (Agent other in GameController.gameController.agentList)
                {
                    if (other == null || other == npc || other.dead || other.zombified || other.prisoner != 0) continue;
                    if (npc.startingChunk == 0) { if (Vector2.Distance(other.tr.position, npc.tr.position) > 12f) continue; }
                    else if (other.startingChunk != npc.startingChunk) continue;
                    string rel = other.relationships.GetRel(player);
                    if (rel == "Hateful" || rel == "Aligned" || rel == "Loyal" || rel == "Submissive") continue;
                    if (other.statusEffects.hasTrait("BloodRestoresHealth") || other.statusEffects.hasTrait("OilRestoresHealth")) continue;
                    n++;
                }
                int cost = npc.determineMoneyCost(n, "BuyRound");
                int n1 = promptstuff.getcash(player);
                modmain.logh("BUYROUND", "bartender=" + npc.agentName + "/" + npc.agentID + " eligible=" + n + " cost=" + cost + " playerMoney=" + n1);
                if (n == 0)
                {
                    modmain.logtsk("buyround", false, "nobody eligible in chunk");
                    return;
                }
                if (n1 < cost)
                {
                    modmain.logtsk("buyround", false, "player cannot afford cost=" + cost + " money=" + n1);
                    npc.Say("That'll be $" + cost + ", you ain't got it.");
                    return;
                }
                int n2 = cost > 0 ? modmain.moneytake(player, cost) : 0;
                if (n2 != cost)
                {
                    if (n2 > 0) modmain.money1(player, n2);
                    player.inventory.MoneyCheck();
                    modmain.logtsk("buyround", false, "money subtract mismatch taken=" + n2 + " cost=" + cost);
                    return;
                }
                player.inventory.MoneyCheck();
                npc.agentInteractions.BuyRound(npc, player);
                modmain.buyroundok = true;
                modmain.logh("BUYROUND", "done costPaid=" + cost + " playerMoneyAfter=" + promptstuff.getcash(player));
            }
            finally
            {
                npc.interactingAgent = previousInteracting == player ? null : previousInteracting;
                npc.someoneInteracting = previousInteracting == player ? false : ok1;
            }
        }

        private static bool verbok(npc1 sheet, string verb)
        {
            return new List<string>(promptstuff.okverbs(sheet.ClassName)).Contains(verb);
        }

        private static void hirenpc(Agent npc, Agent player, npc1 sheet, replydata parsed)
        {
            bool ok1 = verbok(sheet, "hire");
            string c = (sheet.ClassName ?? "").ToLowerInvariant();
            bool ok2 = c == "hacker" || c == "hobo" || c == "thief";
            List<string> tx = modmain.hagtxns(npc.agentName, "hire");
            string s = tx.Count > 0 ? tx[0] : "";
            int n = 0;
            bool chk = s != "" && modmain.PriceOverrides.TryGetValue(npc.agentID + "|" + s, out n);
            Agent previousInteracting = npc.interactingAgent;
            bool previousSomeoneInteracting = npc.someoneInteracting;
            try
            {
                npc.interactingAgent = player;
                int price = chk ? n : (c == "gorilla" ? 6789 : (s != "" ? npc.determineMoneyCost(s) : 0));
                modmain.logh("HIRE", "classGate allowed=" + ok1 + " class=" + sheet.ClassName + " assistClass=" + ok2 + " transaction=" + s + " price=" + price + " haggleOverride=" + chk + " employerBefore=" + (npc.employer != null ? npc.employer.agentName : "none"));
                if (!ok1) { modmain.logtsk("hire", false, "class gate blocked class=" + sheet.ClassName); return; }
                if (npc.employer == player && !modmain.ActiveHacks.ContainsKey(npc.agentID)) { modmain.logh("HIRE", "already employed by player npc=" + npc.agentName + "/" + npc.agentID); return; }
                if (ok2)
                {
                    int numFollowing = npc.FindNumFollowing(player);
                    bool flag = (player.statusEffects.hasTrait("MoreFollowers") && numFollowing < 3) || (player.statusEffects.hasTrait("ZombieArmy") && numFollowing < 5) || numFollowing < 1;
                    if (player.statusEffects.hasTrait("NoFollowers")) flag = false;
                    modmain.logh("HIRE", "assist qualify flag=" + flag + " numFollowing=" + numFollowing);
                    if (!flag) { npc.SayDialogue("WontJoinB"); modmain.logtsk("hire", false, "follower limit or NoFollowers"); return; }
                    if (!npc.moneySuccess(price)) { modmain.logtsk("hire", false, "payment failed price=" + price); return; }
                    npc.agentInteractions.AssistMe(npc, player);
                }
                else
                {
                    npc.agentInteractions.QualifyHireAsProtection(npc, player, price);
                }
                if (npc.employer == player && chk && modmain.PriceOverrides.Remove(npc.agentID + "|" + s)) modmain.logh("HIRE", "cleared hire price override after hire tx=" + s);
                modmain.logh("HIRE", "called npc=" + npc.agentName + "/" + npc.agentID + " job=" + npc.job + " employerIsPlayer=" + (npc.employer == player));
            }
            finally
            {
                npc.interactingAgent = previousInteracting == player ? null : previousInteracting;
                npc.someoneInteracting = previousInteracting == player ? false : previousSomeoneInteracting;
            }
        }

        private static bool findspot(Agent npc, string target, out Vector3 pos)
        {
            pos = Vector3.zero;
            if (nonetgt(target)) return false;
            string s = tgtnorm(target);
            Agent player = GameController.gameController.playerAgent;
            if (s == "player" || s == "me" || s == "here")
            {
                if (player == null) return false;
                pos = player.tr.position;
                return true;
            }
            Agent agentTarget = findnpc(target);
            if (agentTarget != null && Vector2.Distance(npc.tr.position, agentTarget.tr.position) <= 30f)
            {
                pos = agentTarget.tr.position;
                return true;
            }
            ObjectReal best = null;
            float f1 = float.MaxValue;
            foreach (ObjectReal obj in GameController.gameController.objectRealList)
            {
                if (obj == null || obj.destroyed) continue;
                string s1 = tgtnorm(idmini.Label(obj.objectName, obj.GetInstanceID()));
                string s2 = tgtnorm(idmini.shortlbl(obj.objectName, obj.GetInstanceID()));
                string name = tgtnorm(obj.objectName);
                if (s1 != s && s2 != s && name != s) continue;
                float dist = Vector2.Distance(npc.tr.position, obj.tr.position);
                if (dist < f1) { f1 = dist; best = obj; }
            }
            if (best != null && f1 <= 30f)
            {
                pos = best.tr.position;
                modmain.logh("TARGET-SPOT", "target=" + modmain.Esc(target) + " resolved object=" + best.objectName + " dist=" + modmain.F(f1));
                return true;
            }
            modmain.logh("TARGET-SPOT", "target=" + modmain.Esc(target) + " unresolved or beyond 30m bestDist=" + (best != null ? modmain.F(f1) : "none"));
            return false;
        }

        private static void walkto(Agent npc, Agent player, npc1 sheet, replydata parsed, bool ruckus, modmain.qcheck check)
        {
            string verb = ruckus ? "ruckus" : "gohere";
            bool ok1 = verbok(sheet, verb);
            Vector3 pos = Vector3.zero;
            bool ok2 = ok1 && findspot(npc, parsed.Target, out pos);
            if (!ok2 && ruckus && ok1 && nonetgt(parsed.Target))
            {
                pos = npc.tr.position;
                ok2 = true;
            }
            check.GoResolved = ok2;
            check.GoPos = ok2 ? pos : Vector3.zero;
            modmain.logh("EXECUTOR", verb + " classGate allowed=" + ok1 + " class=" + sheet.ClassName + " target=" + modmain.Esc(parsed.Target) + " resolved=" + ok2 + " pos=" + check.GoPos);
            if (!ok1) { modmain.logtsk(verb, false, "class gate blocked class=" + sheet.ClassName); return; }
            if (!ok2) { modmain.logtsk(verb, false, "target unresolved target=" + parsed.Target); return; }
            npc.agentActive = true;
            npc.tempDontMove = false;
            check.PrevCommander = npc.commander;
            check.CommanderSet = npc.commander != player;
            npc.commander = player;
            if (ruckus) npc.agentInteractions.CauseRuckus(npc, player, pos);
            else npc.agentInteractions.GoHere(npc, player, pos);
            modmain.logh("EXECUTOR", verb + " vanilla called job=" + npc.job + " assignedPos=" + npc.assignedPos);
        }

        private static void shakedown1(Agent npc, Agent player, npc1 sheet, replydata parsed, modmain.qcheck check)
        {
            bool ok1 = verbok(sheet, "shakedown");
            Agent victim = ok1 ? findnpc(parsed.Target) : null;
            if (victim == player || victim == npc) victim = null;
            if (victim != null && Vector2.Distance(npc.tr.position, victim.tr.position) > 30f)
            {
                modmain.logh("EXECUTOR", "shakedown victim beyond 30m victim=" + victim.agentName + " dist=" + modmain.F(Vector2.Distance(npc.tr.position, victim.tr.position)));
                victim = null;
            }
            check.ShakedownVictim = victim;
            modmain.logh("EXECUTOR", "shakedown classGate allowed=" + ok1 + " class=" + sheet.ClassName + " target=" + modmain.Esc(parsed.Target) + " victim=" + modmain.npcstate(victim) + " canShakeDown=" + (victim != null && victim.CanShakeDown()) + " alreadyShookDown=" + (victim != null && victim.oma.shookDown));
            if (!ok1) { modmain.logtsk("shakedown", false, "class gate blocked class=" + sheet.ClassName); return; }
            if (victim == null) { modmain.logtsk("shakedown", false, "target unresolved target=" + parsed.Target); return; }
            if (victim.oma.shookDown || !victim.CanShakeDown()) { modmain.logtsk("shakedown", false, "victim cannot be shaken down shookDown=" + victim.oma.shookDown + " canShakeDown=" + victim.CanShakeDown()); check.ShakedownVictim = null; return; }
            npc.agentActive = true;
            npc.tempDontMove = false;
            npc.assignedPos = victim.tr.position;
            npc.agentInteractions.GoHere(npc, player, victim.tr.position);
            modmain.logh("EXECUTOR", "shakedown GoHere issued job=" + npc.job + " victim=" + victim.agentName + "/" + victim.agentID);
        }

        private static void scarenpc(Agent npc, Agent player, npc1 sheet, replydata parsed)
        {
            string s = tgtnorm(parsed.Target);
            if (s.Contains("leavetown") || s.Contains("town"))
            {
                npc.agentInteractions.ThreatenLeaveTown(npc, player);
                modmain.logh("EXECUTOR", "threaten leavetown wantsToExit=" + npc.wantsToExit);
                return;
            }
            int roll = modmain.rng1.Next(1, 11);
            int n = sheet.Charisma - 2;
            modmain.logh("EXECUTOR", "threaten roll=" + roll + " threshold=" + n + " stubbornness=" + sheet.Charisma + " rel=" + sheet.Rel);
            if (roll > n)
            {
                GoalFlee flee = new GoalFlee();
                flee.fleeingAgent = player;
                goalinit(npc, flee);
                npc.brain.Goals.Insert(0, flee);
                npc.SayDialogue("ThreatenedScaredLeaveTown", true);
            }
            else
            {
                npc.relationships.SetRel(player, "Hateful");
                npc.SayDialogue("ThreatenedAngry", true);
            }
        }

        private static void InteractObject(Agent npc, replydata parsed, modmain.qcheck check)
        {
            if (nonetgt(parsed.Target))
            {
                modmain.logtsk("interact", false, "no target");
                return;
            }
            string s = tgtnorm(parsed.Target);
            ObjectReal best = null;
            float f1 = 999f;
            foreach (ObjectReal obj in GameController.gameController.objectRealList)
            {
                if (obj == null || string.IsNullOrEmpty(obj.objectName) || obj.destroyed) continue;
                float dist = Vector2.Distance(npc.tr.position, obj.tr.position);
                if (dist > 30f) continue;
                string s1 = tgtnorm(idmini.Label(obj.objectName, obj.GetInstanceID()));
                string s2 = tgtnorm(idmini.shortlbl(obj.objectName, obj.GetInstanceID()));
                string str = tgtnorm(obj.objectName + " (" + obj.GetInstanceID() + ")");
                string name = tgtnorm(obj.objectName);
                bool wantedHasId = false;
                foreach (char wc in s) if (char.IsDigit(wc)) wantedHasId = true;
                bool match = wantedHasId ? ((s1 == s || s2 == s) || str == s) : (name == s || name.Contains(s) || s.Contains(name));
                if (!match && (s == "switch" || s == "button" || s == "lever") && (name.Contains("switch") || name.Contains("button") || name.Contains("lever"))) match = true;
                if (match && dist < f1) { best = obj; f1 = dist; }
            }
            modmain.logh("TARGET-INTERACT", "target=" + modmain.Esc(parsed.Target) + " chosen=" + modmain.objinfo(best) + " dist=" + modmain.F(f1));
            if (best == null)
            {
                modmain.logtsk("interact", false, "target unresolved target=" + parsed.Target);
                return;
            }
            check.InteractStateBefore = useinfo(best);
            npc.agentActive = true;
            npc.assignedObject = best;
            npc.agentInteractions.GoHere(npc, GameController.gameController.playerAgent, best.tr.position);
            modmain.Instance.StartCoroutine(stealthing.walkuse(npc, best));
        }

        private static string tgtnorm(string target)
        {
            string s = (target ?? "").Trim().ToLowerInvariant();
            bool ok1 = true;
            while (ok1)
            {
                ok1 = false;
                if (s.StartsWith("nearest ")) { s = s.Substring(8).Trim(); ok1 = true; }
                if (s.StartsWith("the ")) { s = s.Substring(4).Trim(); ok1 = true; }
            }
            StringBuilder sb = new StringBuilder();
            foreach (char c in s)
            {
                if (char.IsLetterOrDigit(c)) sb.Append(c);
            }
            string s1 = sb.ToString();
            s1 = s1.Replace("securitycamera", "securitycam");
            s1 = s1.Replace("garbagecan", "trashcan");
            s1 = s1.Replace("airfilter", "airconditioner");
            s1 = s1.Replace("laseremmiter", "laseremitter");
            s1 = s1.Replace("laseremiter", "laseremitter");
            s1 = s1.Replace("refrigerator", "fridge");
            if (s1 == "tv") s1 = "television";
            else if (s1.StartsWith("tv") && s1.Length > 2)
            {
                bool ok2 = true;
                for (int i = 2; i < s1.Length; i++) if (!char.IsDigit(s1[i])) ok2 = false;
                if (ok2) s1 = "television" + s1.Substring(2);
            }
            return s1;
        }

        private static bool nonetgt(string target)
        {
            string s = tgtnorm(target);
            return s.Length == 0 || s == "none";
        }

        private static void smashit(Agent npc, replydata parsed, modmain.qcheck check)
        {
            check.BreakTarget = null;
            if (nonetgt(parsed.Target))
            {
                modmain.logtsk("break", false, "no target, refusing nearest-object wildcard");
                return;
            }
            ObjectReal best = null;
            float f1 = 999f;
            string s = tgtnorm(parsed.Target);
            List<string> breakCandidates = new List<string>();
            int n = 0;
            foreach (ObjectReal obj in GameController.gameController.objectRealList)
            {
                n++;
                if (obj == null || string.IsNullOrEmpty(obj.objectName)) continue;
                float d = Vector2.Distance(npc.tr.position, obj.tr.position);
                if (d > 25f) continue;
                string s1 = tgtnorm(idmini.Label(obj.objectName, obj.GetInstanceID()));
                string s2 = tgtnorm(idmini.shortlbl(obj.objectName, obj.GetInstanceID()));
                string oldLabel = tgtnorm(obj.objectName + " (" + obj.GetInstanceID() + ")");
                string name = tgtnorm(obj.objectName);
                bool wantedHasId = false;
                foreach (char wc in s) if (char.IsDigit(wc)) wantedHasId = true;
                bool match = wantedHasId ? ((s1 == s || s2 == s) || oldLabel == s) : ((s1 == s || s2 == s) || s1.Contains(s) || s.Contains(name) || name.Contains(s));
                if (match) breakCandidates.Add(modmain.objinfo(obj) + " dist=" + modmain.F(d) + " labelNorm=" + s1);
                if (match && d < f1) { best = obj; f1 = d; }
            }
            modmain.logh("TARGET-BREAK", "target=" + modmain.Esc(parsed.Target) + " wantedNorm=" + s + " scanned=" + n + " matches=" + breakCandidates.Count + " [" + string.Join(" | ", breakCandidates.ToArray()) + "] chosen=" + modmain.objinfo(best) + " chosenDist=" + modmain.F(f1));
            if (best == null)
            {
                modmain.logtsk("break", false, "target unresolved target=" + parsed.Target);
                return;
            }
            if (best.objectAgent == null) best.SpawnObjectAgent();
            if (best.objectAgent == null)
            {
                modmain.logtsk("break", false, best.objectName + " has no objectAgent to attack");
                return;
            }
            check.BreakTarget = best;
            modmain.logh("TARGET-BREAK", "objectAgent ready=" + (best.objectAgent != null) + " chosen=" + modmain.objinfo(best));
            npc.assignedPos = best.tr.position;
            npc.agentActive = true;
            Agent player = GameController.gameController.playerAgent;
            npc.agentInteractions.Attack(npc, player, best, true);
            modmain.logtsk("break", true, "vanilla Attack job=" + npc.job + " target=" + best.objectName + " (" + best.GetInstanceID() + ") assignedAgent=" + (npc.assignedAgent != null ? npc.assignedAgent.agentName : "none"));
        }

        private static void grabitem(Agent npc, replydata parsed, modmain.qcheck check)
        {
            check.GrabItem = null;
            string s = tgtnorm(parsed.Target);
            bool ok1 = nonetgt(parsed.Target) || s == "loot" || s == "item" || s == "items" || s == "anything" || s.Contains("inside") || s.Contains("whatdropped") || s.Contains("droppedfrom");
            Item best = null;
            float f1 = 999f;
            string s1 = tgtnorm(parsed.Target);
            List<string> grabCandidates = new List<string>();
            int n = 0;
            bool grabExact = false;
            foreach (Item item in GameController.gameController.itemList)
            {
                n++;
                if (item == null || item.invItem == null) continue;
                float d = Vector2.Distance(npc.tr.position, item.tr.position);
                if (d > 20f) continue;
                string label = tgtnorm(idmini.Label(item.invItem.invItemName, item.GetInstanceID()));
                string shortLabel = tgtnorm(idmini.shortlbl(item.invItem.invItemName, item.GetInstanceID()));
                string oldLabel = tgtnorm(item.invItem.invItemName + " (" + item.GetInstanceID() + ")");
                if ((label == s1 || shortLabel == s1) || oldLabel == s1) { best = item; f1 = d; grabExact = true; grabCandidates.Add(modmain.iteminfo(item) + " dist=" + modmain.F(d) + " EXACT"); break; }
                string name = tgtnorm(item.invItem.invItemName);
                bool wantedHasId = false;
                foreach (char wc in s1) if (char.IsDigit(wc)) wantedHasId = true;
                bool match = ok1 ? d <= 6f : (wantedHasId ? ((label == s1 || shortLabel == s1) || oldLabel == s1) : (name == s1 || name.Contains(s1) || s1.Contains(name)));
                if (match) grabCandidates.Add(modmain.iteminfo(item) + " dist=" + modmain.F(d) + " labelNorm=" + label);
                if (match && d < f1) { best = item; f1 = d; }
            }
            modmain.logh("TARGET-GRAB", "target=" + modmain.Esc(parsed.Target) + " wantedNorm=" + s1 + " scanned=" + n + " matches=" + grabCandidates.Count + " exact=" + grabExact + " [" + string.Join(" | ", grabCandidates.ToArray()) + "] chosen=" + modmain.iteminfo(best) + " chosenDist=" + modmain.F(f1));
            modmain.Instance.LogInfo("Grab target=" + parsed.Target + " best=" + (best != null ? best.invItem.invItemName + " (" + best.GetInstanceID() + ")" : "none"));
            if (best == null) { modmain.logtsk("grab", false, "target unresolved target=" + parsed.Target); modmain.lognear("GRAB-UNRESOLVED-NEARBY", npc); return; }
            check.GrabItem = best;
            npc.assignedPos = best.tr.position;
            if (npc.defaultGoal != "GoGet") npc.SetPreviousDefaultGoal(npc.defaultGoal);
            npc.SetGoGettingTarget(best);
            npc.SetDefaultGoal("GoGet");
            npc.agentActive = true;
            modmain.logh("TARGET-GRAB", "GoGet set defaultGoal=" + npc.defaultGoal + " previous=" + npc.previousDefaultGoal + " goGetting=" + modmain.iteminfo(npc.goGettingTarget) + " npc=" + modmain.npcstate(npc));
            modmain.logtsk("grab", true, "vanilla GoGet target=" + best.invItem.invItemName + " (" + best.GetInstanceID() + ") defaultGoal=" + npc.defaultGoal);
        }

        public static void cleardoors(Agent npc)
        {
            int n = 0;
            List<string> doorIds = new List<string>();
            foreach (ObjectReal obj in GameController.gameController.objectRealList)
            {
                if (obj == null || obj.objectName != "Door") continue;
                float f1 = Vector2.Distance(npc.tr.position, obj.tr.position);
                if (f1 > 30f) continue;
                if (npc.startingChunk != 0 && obj.startingChunk != npc.startingChunk && f1 > 8f) continue;
                Door door = obj as Door;
                if (door != null)
                {
                    if (!door.noEntryCleared || !door.canComeIn) doorIds.Add(obj.GetInstanceID() + "@" + modmain.F(f1) + "m locked=" + door.locked);
                    door.noEntryCleared = true;
                    door.canComeIn = true;
                    n++;
                }
            }
            modmain.logh("DOORS", "ClearNearbyDoors npc=" + npc.agentName + "/" + npc.agentID + " doorsWithin30m=" + n + " newlyCleared=" + doorIds.Count + " [" + string.Join(", ", doorIds.ToArray()) + "]");
        }

        public static void goalinit(Agent npc, Goal goal)
        {
            goal.gc = GameController.gameController;
            goal.agent = npc;
            goal.brain = npc.brain;
        }


        private static void trdprop(Agent npc, Agent player, npc1 sheet, replydata parsed)
        {
            try
            {
                int n = modmain.moneyall(player);
                if (!parsed.AmountSet || parsed.AmountRaw < 1)
                {
                    string reason = "missing or invalid amount amountRaw=" + parsed.AmountRaw + " amountSet=" + parsed.AmountSet;
                    modmain.logh("TRADE-PENDING", "verdict=FAIL reason=" + reason + " target=" + modmain.Esc(parsed.Target) + " playerBalance=" + n + " npc=" + npc.agentName + "/" + npc.agentID);
                    modmain.savetrade(npc, false, reason);
                    modmain.logtsk("trade", false, reason);
                    return;
                }
                int n1 = Mathf.Clamp(parsed.AmountRaw, 1, 9999);
                int n2 = 0;
                int num = n1;
                if (npc.dead || player == null || player.dead || modmain.isangry(npc, player))
                {
                    string reason = "seller dead, player dead, or seller hostile";
                    modmain.logh("TRADE-PENDING", "verdict=FAIL reason=" + modmain.Esc(reason) + " target=" + modmain.Esc(parsed.Target) + " amount=" + num + " playerBalance=" + n + " npc=" + npc.agentName + "/" + npc.agentID);
                    modmain.savetrade(npc, false, reason);
                    modmain.logtsk("trade", false, reason);
                    return;
                }
                InvItem item = null;
                string s = tgtnorm(parsed.Target);
                foreach (InvItem candidate in npc.inventory.InvItemList)
                {
                    if (candidate != null && candidate.invItemCount > 0 && tgtnorm(candidate.invItemName) == s) { item = candidate; break; }
                }
                if (item == null)
                {
                    string reason = "item not in seller inventory target=" + parsed.Target;
                    modmain.logh("TRADE-PENDING", "verdict=FAIL reason=" + modmain.Esc(reason) + " amount=" + num + " playerBalance=" + n + " npc=" + npc.agentName + "/" + npc.agentID + " npcInv{" + modmain.invinfo(npc) + "}");
                    modmain.savetrade(npc, false, reason);
                    modmain.logtsk("trade", false, reason);
                    return;
                }
                if (item.invItemName == "Money" || item.invItemName == "Fist" || item.questItem || item.CantDrop(npc))
                {
                    string reason = "item not tradeable item=" + item.invItemName + " questItem=" + item.questItem;
                    modmain.logh("TRADE-PENDING", "verdict=FAIL reason=" + modmain.Esc(reason) + " amount=" + num + " playerBalance=" + n + " npc=" + npc.agentName + "/" + npc.agentID);
                    modmain.savetrade(npc, false, reason);
                    modmain.logtsk("trade", false, reason);
                    return;
                }
                n2 = modmain.discget(npc, "item:" + modmain.discnorm(item.invItemName));
                if (n2 > 0)
                {
                    num = Mathf.Max(1, Mathf.RoundToInt(n1 * (100 - n2) / 100f));
                    modmain.logh("TRADE-DISCOUNT", "item=" + item.invItemName + " originalAmount=" + n1 + " discountPercent=" + n2 + " finalAmount=" + num + " npc=" + npc.agentName + "/" + npc.agentID);
                }
                if (n < num)
                {
                    string reason = "insufficient funds item=" + item.invItemName + " originalAmount=" + n1 + " discountPercent=" + n2 + " amount=" + num + " playerBalance=" + n;
                    modmain.logh("TRADE-PENDING", "verdict=FAIL reason=" + modmain.Esc(reason) + " npc=" + npc.agentName + "/" + npc.agentID + " itemStaysWithSeller=true");
                    modmain.savetrade(npc, false, reason);
                    modmain.logtsk("trade", false, reason);
                    modmain.trdhist(sheet, "[trade failed: player only had $" + n + ", price was $" + num + " for " + item.invItemName + ", item not sold]");
                    modmain.trdsay(npc, "That is $" + num + ". You only got $" + n + ".");
                    return;
                }
                modmain.tradebox existing;
                if (modmain.PendingTrades.TryGetValue(npc.agentID, out existing) && existing.Npc == npc)
                {
                    modmain.tradecancel(existing, "replaced by a new trade proposal", false, "");
                }
                modmain.tradebox trade = new modmain.tradebox();
                trade.TradeId = modmain.nexttrd++;
                trade.Npc = npc;
                trade.npc1 = sheet;
                trade.Item = item;
                trade.ItemName = item.invItemName;
                trade.ItemCountSnapshot = item.invItemCount;
                trade.Amount = num;
                trade.CreatedAt = Time.time;
                modmain.PendingTrades[npc.agentID] = trade;
                string okReason = "item=" + item.invItemName + " count=" + item.invItemCount + " originalAmount=" + n1 + " discountPercent=" + n2 + " amount=" + num + " playerBalance=" + n + " expiresInSec=60 confirm=interaction menu button";
                modmain.logh("TRADE-PENDING", "verdict=PENDING " + modmain.Esc(okReason) + " npc=" + npc.agentName + "/" + npc.agentID + " nothingMoved=true");
                modmain.savetrade(npc, true, okReason);
                modmain.trdhist(sheet, "[trade pending: " + item.invItemName + " for $" + num + ", waiting for player to confirm at interaction menu, nothing sold yet]");
                modmain.trdsay(npc, modmain.trdlbl(item) + " for $" + num + ". Interact with me to confirm.");
            }
            catch (Exception ex)
            {
                modmain.LogError("TRADE", ex, "TradeProposal target=" + parsed.Target + " amountRaw=" + parsed.AmountRaw);
                modmain.savetrade(npc, false, "exception " + ex.Message);
                modmain.logtsk("trade", false, ex.Message);
            }
        }
        private static void GiveItem(Agent npc, Agent player, replydata parsed)
        {
            modmain.logh("GIVE", "begin target=" + modmain.Esc(parsed.Target) + " amount=" + parsed.Amount + " npcInv{" + modmain.invinfo(npc) + "} playerInv{" + modmain.invinfo(player) + "}");
            InvItem item = FindItem(npc, parsed.Target);
            if (item == null)
            {
                modmain.logh("GIVE", "FAIL item not in npc inventory target=" + modmain.Esc(parsed.Target));
                modmain.logtsk("give", false, "item not owned target=" + parsed.Target);
                return;
            }
            int n = Mathf.Min(parsed.Amount, item.invItemCount);
            modmain.logh("GIVE", "item=" + item.invItemName + " owned=" + item.invItemCount + " requested=" + parsed.Amount + " giving=" + n + " partial=" + (n < parsed.Amount));
            if (modmain.durachk(item) && item.invItemName != "Money")
            {
                npc.inventory.GiveItem(item, player);
                modmain.logh("GIVE", "vanilla GiveItem done npcInv{" + modmain.invinfo(npc) + "} playerInv{" + modmain.invinfo(player) + "}");
                return;
            }
            if (!player.inventory.hasEmptySlotForItem(item))
            {
                modmain.logh("GIVE", "player inventory full, dropping amount at npc feet");
                npc.inventory.DropItemAmount(item, n);
                return;
            }
            InvItem added = player.inventory.AddItem(item.invItemName, n, item.contents, item.chunks, item.sectors, -1, true, false, 0, 0, false, item.itemType, item.isWeapon, item.tiedToItemCode, item.identifiedContents, item.specificChunk, item.specificSector, -1, item.maxAmmo, item.itemValue, false);
            if (added == null)
            {
                modmain.logh("GIVE", "player AddItem returned null, dropping amount at npc feet");
                npc.inventory.DropItemAmount(item, n);
                modmain.logh("GIVE", "drop fallback done npcInv{" + modmain.invinfo(npc) + "}");
                return;
            }
            npc.inventory.SubtractFromItemCount(item, n);
            if (item.invItemName == "Money") { npc.inventory.MoneyCheck(); player.inventory.MoneyCheck(); }
            modmain.logh("GIVE", "transfer done npcInv{" + modmain.invinfo(npc) + "} playerInv{" + modmain.invinfo(player) + "}");
        }

        private static void DropItem(Agent npc, replydata parsed)
        {
            modmain.logh("DROP", "begin target=" + modmain.Esc(parsed.Target) + " amount=" + parsed.Amount + " npcInv{" + modmain.invinfo(npc) + "}");
            string s = tgtnorm(parsed.Target);
            if (s == "inventory" || s == "everything" || s == "allitems" || s == "all")
            {
                List<InvItem> dropAll = new List<InvItem>(npc.inventory.InvItemList);
                int n = 0;
                foreach (InvItem stack in dropAll)
                {
                    if (stack == null || stack.invItemCount <= 0) continue;
                    modmain.logh("DROP", "drop inventory stack item=" + stack.invItemName + " count=" + stack.invItemCount);
                    npc.inventory.DropItemAmount(stack, stack.invItemCount);
                    n++;
                }
                modmain.logh("DROP", "drop inventory done stacks=" + n + " npcInv{" + modmain.invinfo(npc) + "}");
                if (n == 0) modmain.logtsk("drop", false, "inventory empty, nothing to drop");
                return;
            }
            InvItem item = FindItem(npc, parsed.Target);
            if (item == null)
            {
                modmain.logh("DROP", "FAIL item not owned target=" + modmain.Esc(parsed.Target));
                modmain.logtsk("drop", false, "item not owned target=" + parsed.Target);
                return;
            }
            int n1 = Mathf.Clamp(parsed.Amount, 1, item.invItemCount);
            modmain.logh("DROP", "dropping item=" + item.invItemName + " owned=" + item.invItemCount + " requested=" + parsed.Amount + " dropping=" + n1);
            npc.inventory.DropItemAmount(item, n1);
            modmain.logh("DROP", "done npcInv{" + modmain.invinfo(npc) + "}");
        }

        private static InvItem FindItem(Agent npc, string target)
        {
            if (npc == null || npc.inventory == null || string.IsNullOrEmpty(target)) return null;
            string s = tgtnorm(target);
            InvItem prefix = null;
            InvItem substring = null;
            foreach (InvItem item in npc.inventory.InvItemList)
            {
                if (item == null || string.IsNullOrEmpty(item.invItemName) || item.invItemCount <= 0) continue;
                string name = tgtnorm(item.invItemName);
                string s1 = tgtnorm(idmini.Label(item.invItemName, item.itemNetID));
                string s2 = tgtnorm(idmini.shortlbl(item.invItemName, item.itemNetID));
                if (name == s || (s1 == s || s2 == s)) return item;
                if (prefix == null && (name.StartsWith(s) || s.StartsWith(name))) prefix = item;
                if (substring == null && (name.Contains(s) || s.Contains(name))) substring = item;
            }
            return prefix ?? substring;
        }

        private static PlayfieldObject findhack(Agent npc, string target)
        {
            if (nonetgt(target)) return null;
            string s = tgtnorm(target);
            PlayfieldObject best = null;
            float f1 = float.MaxValue;
            int n = 0;
            foreach (ObjectReal obj in GameController.gameController.objectRealList)
            {
                if (obj == null || obj.destroyed) continue;
                string s1 = tgtnorm(idmini.Label(obj.objectName, obj.GetInstanceID()));
                string s2 = tgtnorm(idmini.shortlbl(obj.objectName, obj.GetInstanceID()));
                string name = tgtnorm(obj.objectName);
                bool hackWantedHasDigit = false;
                foreach (char wc in s) if (char.IsDigit(wc)) hackWantedHasDigit = true;
                bool match = (s1 == s || s2 == s) || name == s || (!hackWantedHasDigit && s.Contains("computer") && name.Contains("computer"));
                if (!match) continue;
                float dist = Vector2.Distance(npc.tr.position, obj.tr.position);
                if (!obj.hackable || !obj.functional || obj.hiredHackerHacking || dist > 25f) { n++; continue; }
                if (dist < f1) { f1 = dist; best = obj; }
            }
            if (best != null)
            {
                modmain.logh("TARGET-HACK", "target=" + modmain.Esc(target) + " resolved object=" + best.objectName + " dist=" + modmain.F(f1) + " rejectedNonHackableOrFar=" + n);
                return best;
            }
            Agent agentTarget = findnpc(target);
            if (agentTarget != null)
            {
                float agentDist = Vector2.Distance(npc.tr.position, agentTarget.tr.position);
                bool agentHackable = (agentTarget.hackable && agentTarget.isPlayer == 0) || agentTarget.slaveOwners.Count > 0;
                if (!agentHackable || agentTarget.dead || agentTarget.hiredHackerHacking || agentDist > 25f)
                {
                    modmain.logh("TARGET-HACK", "target=" + modmain.Esc(target) + " agent rejected hackable=" + agentHackable + " dead=" + agentTarget.dead + " alreadyHacked=" + agentTarget.hiredHackerHacking + " dist=" + modmain.F(agentDist));
                    return null;
                }
                modmain.logh("TARGET-HACK", "target=" + modmain.Esc(target) + " resolved agent=" + agentTarget.agentName + "/" + agentTarget.agentID + " dist=" + modmain.F(agentDist));
            }
            return agentTarget;
        }

        private static Agent findnpc(string target)
        {
            if (nonetgt(target))
            {
                return null;
            }
            string s = tgtnorm(target);
            Agent best = null;
            float f1 = float.MaxValue;
            Agent player = GameController.gameController.playerAgent;
            if (s == "player")
            {
                modmain.logh("TARGET-AGENT", "target=" + modmain.Esc(target) + " resolved Player");
                return player;
            }
            List<string> candidates = new List<string>();
            int n = 0;
            foreach (Agent other in GameController.gameController.agentList)
            {
                n++;
                if (other == null || other.dead) continue;
                string s1 = tgtnorm(other.agentName + " (" + other.agentRealName + ") #" + idmini.For(other.agentName, other.agentID));
                string s2 = tgtnorm(other.agentName + " #" + idmini.For(other.agentName, other.agentID));
                string realName = tgtnorm(other.agentRealName);
                bool wantedHasDigit = false;
                foreach (char wc in s) if (char.IsDigit(wc)) wantedHasDigit = true;
                bool agentMatch = wantedHasDigit ? ((s1 == s || s2 == s)) : ((s1 == s || s2 == s) || s1.Contains(s) || (realName.Length > 0 && s.Contains(realName)));
                if (agentMatch)
                {
                    float dist = player != null ? Vector2.Distance(player.tr.position, other.tr.position) : 0f;
                    candidates.Add(other.agentName + " (" + modmain.Esc(other.agentRealName) + ") id=" + other.agentID + " distToPlayer=" + modmain.F(dist) + " labelNorm=" + s1);
                    if (dist < f1)
                    {
                        f1 = dist;
                        best = other;
                    }
                }
            }
            modmain.logh("TARGET-AGENT", "target=" + modmain.Esc(target) + " wantedNorm=" + s + " scanned=" + n + " matches=" + candidates.Count + " [" + string.Join(" | ", candidates.ToArray()) + "] chosen=" + modmain.npcstate(best));
            return best;
        }

        private static void Unlock(Agent npc, replydata parsed, bool lockpick = false)
        {
            if (nonetgt(parsed.Target))
            {
                modmain.TerminalUnlockFailures[npc.agentID] = "no target";
                modmain.logtsk("unlock", false, "no target, refusing nearest-door wildcard");
                return;
            }
            string s = tgtnorm(parsed.Target);
            ObjectReal best = null;
            List<string> doorCandidates = new List<string>();
            foreach (ObjectReal obj in GameController.gameController.objectRealList)
            {
                if (obj == null || (obj.objectName != "Door" && obj.objectName != "Safe")) continue;
                float f1 = Vector2.Distance(npc.tr.position, obj.tr.position);
                if (f1 <= 30f) doorCandidates.Add(modmain.objinfo(obj) + " dist=" + modmain.F(f1));
                string s1 = tgtnorm(idmini.Label(obj.objectName, obj.GetInstanceID()));
                string s2 = tgtnorm(idmini.shortlbl(obj.objectName, obj.GetInstanceID()));
                string str = tgtnorm(obj.objectName + " (" + obj.GetInstanceID() + ")");
                if ((s1 == s || s2 == s) || str == s || s == tgtnorm(obj.GetInstanceID().ToString()))
                {
                    best = obj;
                    break;
                }
            }
            modmain.logh("TARGET-UNLOCK", "target=" + modmain.Esc(parsed.Target) + " wantedNorm=" + s + " exactDoor=" + modmain.objinfo(best) + " doorsWithin30m=" + doorCandidates.Count + " [" + string.Join(" | ", doorCandidates.ToArray()) + "]");
            bool unlockWantedHasDigit = false;
            foreach (char wc in s) if (char.IsDigit(wc)) unlockWantedHasDigit = true;
            if (best == null && !unlockWantedHasDigit && (s.StartsWith("door") || s.StartsWith("safe")))
            {
                string wantedType = s.StartsWith("door") ? "door" : "safe";
                float bestDist = 999f;
                foreach (ObjectReal obj in GameController.gameController.objectRealList)
                {
                    if (obj == null || tgtnorm(obj.objectName) != wantedType) continue;
                    Door d = obj as Door;
                    Safe sf = obj as Safe;
                    if ((d == null || !d.locked) && (sf == null || !sf.locked)) continue;
                    float dist = Vector2.Distance(npc.tr.position, obj.tr.position);
                    if (dist < bestDist) { best = obj; bestDist = dist; }
                }
            }
            if (best == null)
            {
                modmain.TerminalUnlockFailures[npc.agentID] = "no locked door/safe resolved target=" + parsed.Target;
                modmain.logtsk("unlock", false, "no locked door resolved for target=" + parsed.Target);
                modmain.lognear("UNLOCK-UNRESOLVED-NEARBY", npc);
                return;
            }
            modmain.logh("TARGET-UNLOCK", "chosen=" + modmain.objinfo(best) + " closestFallback=" + (s.StartsWith("door") || s.StartsWith("safe")) + " lockpick=" + lockpick);
            Door chosenDoor = best as Door;
            Safe chosenSafe = best as Safe;
            if ((chosenDoor != null && !chosenDoor.locked) || (chosenSafe != null && !chosenSafe.locked))
            {
                modmain.TerminalUnlockFailures[npc.agentID] = "already unlocked";
                modmain.logtsk("unlock", false, "already unlocked target=" + idmini.Label(best.objectName, best.GetInstanceID()));
                return;
            }
            npc.agentActive = true;
            npc.assignedObject = best;
            if (lockpick && best is Door) npc.agentInteractions.LockpickDoor(npc, GameController.gameController.playerAgent, best);
            else npc.agentInteractions.GoHere(npc, GameController.gameController.playerAgent, best.tr.position);
            modmain.logh("TARGET-UNLOCK", (lockpick ? "LockpickDoor called" : "GoHere unlock") + " job=" + npc.job + " assignedObject=" + modmain.objinfo(npc.assignedObject) + " npc=" + modmain.npcstate(npc));
            modmain.Instance.StartCoroutine(stealthing.walkloot(npc, best, true, lockpick));
        }

        private static void stealit(Agent npc, replydata parsed)
        {
            if (nonetgt(parsed.Target))
            {
                modmain.logtsk("steal", false, "no target, refusing nearest-container wildcard");
                return;
            }
            ObjectReal best = null;
            float f1 = float.MaxValue;
            string s = tgtnorm(parsed.Target);
            if (s.Contains("garbagecan")) s = s.Replace("garbagecan", "trashcan");
            if (s.Contains("refrigerator")) s = s.Replace("refrigerator", "fridge");
            List<string> stealCandidates = new List<string>();
            int n = 0;
            foreach (ObjectReal obj in GameController.gameController.objectRealList)
            {
                n++;
                if (obj == null) continue;
                string name = obj.objectName;
                if (name != "Chest" && name != "ChestBasic" && name != "Safe" && name != "Fridge" && name != "Refrigerator" && name != "TrashCan" && name != "Crate" && name != "Locker" && name != "Desk" && name != "Shelf") continue;
                string s1 = tgtnorm(idmini.Label(name, obj.GetInstanceID()));
                string s2 = tgtnorm(idmini.shortlbl(name, obj.GetInstanceID()));
                string oldLabel = tgtnorm(name + " (" + obj.GetInstanceID() + ")");
                string containerName = tgtnorm(name).Replace("refrigerator", "fridge");
                bool wantedHasId = false;
                foreach (char wc in s) if (char.IsDigit(wc)) wantedHasId = true;
                bool match = wantedHasId ? ((s1 == s || s2 == s) || oldLabel == s) : ((s1 == s || s2 == s) || s1.Contains(s) || s.Contains(containerName) || containerName.Contains(s));
                float dist = Vector2.Distance(npc.tr.position, obj.tr.position);
                stealCandidates.Add(modmain.objinfo(obj) + " dist=" + modmain.F(dist) + " match=" + match);
                if (!match) continue;
                if (dist < f1)
                {
                    f1 = dist;
                    best = obj;
                }
            }
            modmain.logh("TARGET-STEAL", "target=" + modmain.Esc(parsed.Target) + " wantedNorm=" + s + " scanned=" + n + " containers=[" + string.Join(" | ", stealCandidates.ToArray()) + "] chosen=" + modmain.objinfo(best) + " chosenDist=" + modmain.F(f1));
            if (best == null)
            {
                modmain.logtsk("steal", false, "container unresolved target=" + parsed.Target);
                modmain.lognear("STEAL-UNRESOLVED-NEARBY", npc);
                return;
            }
            npc.agentActive = true;
            npc.agentInteractions.GoHere(npc, GameController.gameController.playerAgent, best.tr.position);
            npc.assignedObject = best;
            modmain.logh("TARGET-STEAL", "GoHere called job=" + npc.job + " assignedObject=" + modmain.objinfo(npc.assignedObject) + " npc=" + modmain.npcstate(npc));
            modmain.Instance.StartCoroutine(stealthing.walkloot(npc, best));
        }
    }

    public static class stealthing
    {
        public static IEnumerator walkloot(Agent npc, ObjectReal target, bool unlockOnly = false, bool lockpick = false)
        {
            int gen = modmain.QueueGenerations.ContainsKey(npc.agentID) ? modmain.QueueGenerations[npc.agentID] : 0;
            modmain.logh("LOOT", "LootWhenArrived begin target=" + modmain.objinfo(target) + " npc=" + modmain.npcstate(npc));
            float f1 = 0f;
            Vector3 lastPos = npc.tr.position;
            float f2 = 0f;
            while (f1 < 25f)
            {
                if (gen != 0 && (!modmain.QueueGenerations.ContainsKey(npc.agentID) || modmain.QueueGenerations[npc.agentID] != gen)) yield break;
                if (target == null || target.destroyed) { modmain.logh("TARGET", "target broken/destroyed, call invalid, aborting"); yield break; }
                if (npc == null || npc.dead || target == null)
                {
                    modmain.logh("LOOT", "abort waited=" + modmain.F(f1) + " npcNull=" + (npc == null) + " npcDead=" + (npc != null && npc.dead) + " targetNull=" + (target == null));
                    yield break;
                }
                float t1 = Vector2.Distance(npc.tr.position, target.tr.position);
                float t2 = Vector2.Distance(npc.tr.position, npc.assignedPos);
                if (modmain.verbon()) modmain.logh("LOOT-POLL", "waited=" + modmain.F(f1) + "/25 dist=" + modmain.F(t1) + " job=" + modmain.Esc(npc.job) + " pos=" + npc.tr.position + " target=" + modmain.objinfo(target) + " goals{" + modmain.goalsinfo(npc) + "}");
                if (t1 < 1.4f || (t2 < 0.8f && t1 < 2.2f))
                {
                    try
                    {
                        Door door = target as Door;
                        if (door != null && door.locked && lockpick)
                        {
                            modmain.logh("LOOT", "lockpicking door, waiting for vanilla lockpick job");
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
                                modmain.TerminalUnlockFailures[npc.agentID] = "no matching key chunk=" + door.startingChunk + " sector=" + door.startingSector;
                                modmain.logtsk("unlock", false, "npc has no matching key for Door (" + door.GetInstanceID() + ") chunk=" + door.startingChunk + " sector=" + door.startingSector + " npcInv{" + modmain.invinfo(npc) + "}");
                                yield break;
                            }
                            npc.inventory.SubtractFromItemCount(key, 1);
                            door.Unlock();
                            door.noEntryCleared = true;
                            door.canComeIn = true;
                            door.OpenDoor(npc);
                            modmain.logh("LOOT", "door unlocked with " + key.invItemName + " lockedAfter=" + door.locked);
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
                                modmain.TerminalUnlockFailures[npc.agentID] = "no matching SafeCombination chunk=" + safe.startingChunk;
                                modmain.logtsk("unlock", false, "npc has no matching SafeCombination for Safe (" + safe.GetInstanceID() + ") chunk=" + safe.startingChunk + " npcInv{" + modmain.invinfo(npc) + "}");
                                yield break;
                            }
                            npc.inventory.SubtractFromItemCount(combo, 1);
                            safe.locked = false;
                            safe.hackable = false;
                            modmain.logh("LOOT", "safe unlocked with SafeCombination lockedAfter=" + safe.locked);
                        }
                        else if (safe != null && safe.locked)
                        {
                            modmain.TerminalUnlockFailures[npc.agentID] = "safe locked, unlock first";
                            modmain.logtsk("steal", false, "Safe is locked, unlock first target=" + target.objectName + " (" + target.GetInstanceID() + ")");
                            yield break;
                        }
                        bool ok1 = unlockOnly;
                        if (!unlockOnly && door == null && target.objectInvDatabase != null && target.objectInvDatabase.InvItemList != null)
                        {
                            List<InvItem> lootCopy = new List<InvItem>(target.objectInvDatabase.InvItemList);
                            foreach (InvItem lootItem in lootCopy)
                            {
                                if (lootItem == null || lootItem.invItemCount <= 0) continue;
                                int lootCount = lootItem.invItemCount;
                                if (!npc.inventory.hasEmptySlotForItem(lootItem))
                                {
                                    modmain.logh("LOOT", "npc inventory full, leaving " + lootItem.invItemName + " x" + lootCount + " in " + target.objectName);
                                    continue;
                                }
                                InvItem lootAdded = npc.inventory.AddItem(lootItem.invItemName, lootCount, lootItem.contents, lootItem.chunks, lootItem.sectors, -1, true, false, 0, 0, false, lootItem.itemType, lootItem.isWeapon, lootItem.tiedToItemCode, lootItem.identifiedContents, lootItem.specificChunk, lootItem.specificSector, -1, lootItem.maxAmmo, lootItem.itemValue, false);
                                if (lootAdded == null)
                                {
                                    modmain.logh("LOOT", "AddItem returned null, leaving " + lootItem.invItemName + " x" + lootCount + " in " + target.objectName + " (" + target.GetInstanceID() + ")");
                                    continue;
                                }
                                target.objectInvDatabase.SubtractFromItemCount(lootItem, lootCount);
                                ok1 = true;
                                modmain.logh("LOOT", "transferred " + lootItem.invItemName + " x" + lootCount + " from " + target.objectName + " (" + target.GetInstanceID() + ")");
                            }
                        }
                        if (!ok1)
                        {
                            modmain.logh("LOOT", "Interact begin npcInvBefore{" + modmain.invinfo(npc) + "}");
                            target.Interact(npc);
                        }
                        modmain.logh("LOOT", "loot done transferred=" + ok1 + " waited=" + modmain.F(f1) + " npcInvAfter{" + modmain.invinfo(npc) + "} npc=" + modmain.npcstate(npc));
                    }
                    catch (Exception ex)
                    {
                        modmain.Instance.LogWarning("Container loot failed: " + ex.Message);
                        modmain.LogError("LOOT", ex, "Interact target=" + modmain.objinfo(target));
                    }
                    yield break;
                }
                if (Vector2.Distance(npc.tr.position, lastPos) < 0.05f) f2 += 0.5f;
                else { f2 = 0f; lastPos = npc.tr.position; }
                if (f2 >= 3f)
                {
                    f2 = 0f;
                    npc.agentActive = true;
                    npc.tempDontMove = false;
                    if (lockpick && target is Door) npc.agentInteractions.LockpickDoor(npc, GameController.gameController.playerAgent, target);
                    else npc.agentInteractions.GoHere(npc, GameController.gameController.playerAgent, target.tr.position);
                    modmain.logh("LOOT", "stuck, path re-issued dist=" + modmain.F(t1) + " target=" + modmain.objinfo(target) + " job=" + npc.job);
                }
                f1 += 0.5f;
                yield return new WaitForSeconds(0.5f);
            }
            modmain.logh("LOOT", "TIMEOUT 25s target=" + modmain.objinfo(target) + " npc=" + modmain.npcstate(npc));
            modmain.lognear("LOOT-TIMEOUT-NEARBY", npc);
        }

        public static IEnumerator walkuse(Agent npc, ObjectReal target)
        {
            int gen = modmain.QueueGenerations.ContainsKey(npc.agentID) ? modmain.QueueGenerations[npc.agentID] : 0;
            modmain.logh("INTERACT", "begin target=" + modmain.objinfo(target) + " npc=" + modmain.npcstate(npc));
            float f1 = 0f;
            Vector3 lastPos = npc.tr.position;
            float f2 = 0f;
            while (f1 < 25f)
            {
                if (gen != 0 && (!modmain.QueueGenerations.ContainsKey(npc.agentID) || modmain.QueueGenerations[npc.agentID] != gen)) yield break;
                if (target == null || target.destroyed) { modmain.logh("TARGET", "target broken/destroyed, call invalid, aborting"); yield break; }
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
                        modmain.logh("INTERACT", "done target=" + modmain.objinfo(target) + " waited=" + modmain.F(f1));
                    }
                    catch (Exception ex) { modmain.LogError("INTERACT", ex, "Interact target=" + modmain.objinfo(target)); }
                    yield break;
                }
                if (Vector2.Distance(npc.tr.position, lastPos) < 0.05f) f2 += 0.5f;
                else { f2 = 0f; lastPos = npc.tr.position; }
                if (f2 >= 3f)
                {
                    f2 = 0f;
                    npc.agentActive = true;
                    npc.agentInteractions.GoHere(npc, GameController.gameController.playerAgent, target.tr.position);
                    modmain.logh("INTERACT", "stuck, GoHere re-issued dist=" + modmain.F(dist) + " target=" + modmain.objinfo(target));
                }
                f1 += 0.5f;
                yield return new WaitForSeconds(0.5f);
            }
            modmain.logh("INTERACT", "TIMEOUT target=" + modmain.objinfo(target));
        }
    }

    public static class tardai
    {
        public static string Chat(string baseUrl, string model, string prompt)
        {
            string url = baseUrl.TrimEnd('/') + "/api/chat";
            string body = "{\"model\":\"" + jsesc(model) + "\",\"think\":false,\"stream\":false," +
                "\"options\":{\"num_predict\":200,\"temperature\":0.8,\"repeat_penalty\":1.1}," +
                "\"messages\":[{\"role\":\"user\",\"content\":\"" + jsesc(prompt) + "\"}]}";
            modmain.logh("OLLAMA-CLIENT", "Chat url=" + url + " model=" + model + " promptChars=" + prompt.Length + " bodyChars=" + body.Length);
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
                modmain.logh("OLLAMA-CLIENT", "response status=" + response.StatusCode + " jsonChars=" + json.Length);
                modmain.loghb("OLLAMA-RESPONSE", "full ollama json", json);
                string s = getjsonmsg(json);
                modmain.logh("OLLAMA-CLIENT", "extracted null=" + (s == null) + " chars=" + (s != null ? s.Length : 0));
                return s;
            }
        }


        public static string getjsonmsg(string json)
        {
            if (json == null)
            {
                modmain.logh("EXTRACT", "FAIL json null");
                return null;
            }
            string s = "\"content\"";
            int n = json.IndexOf(s, StringComparison.Ordinal);
            if (n >= 0)
            {
                int n1 = json.IndexOf(':', n + s.Length);
                int n2 = n1 >= 0 ? n1 + 1 : -1;
                while (n2 >= 0 && n2 < json.Length && char.IsWhiteSpace(json[n2])) n2++;
                if (n2 < 0 || n2 >= json.Length || json[n2] != '"')
                {
                    modmain.logh("EXTRACT", "FAIL content value is not a string");
                    return null;
                }
                int num = n2;
                n = num >= 0 ? num - s.Length : -1;
                s = "\"content\":\"";
                if (n >= 0 && json.Substring(num, 1) == "\"") n = num - (s.Length - 1);
            }
            modmain.logh("EXTRACT", "jsonChars=" + json.Length + " contentMarkerIndex=" + n);
            if (n < 0)
            {
                modmain.loghb("EXTRACT-FAIL-JSON", "json with no content marker", json);
                return null;
            }
            n += s.Length;
            StringBuilder sb = new StringBuilder();
            for (int i = n; i < json.Length; i++)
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
            modmain.logh("EXTRACT", "extracted chars=" + extracted.Length);
            modmain.loghb("EXTRACTED", "extracted content", extracted);
            return extracted;
        }

        public static string jsesc(string text)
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
