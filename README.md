# SOR LLM NPC

Streets of Rogue mod: talk to NPCs in plain language. They answer in character and can act on what you negotiate.

**Download:** grab `SorLlmNpc-v1.0.1.zip` from the [Releases](../../releases) page, extract it into your Streets of Rogue folder, and pick a model provider below. BepInEx is included in the zip.

character and can act on what you negotiate.

## Install
1. Extract this zip into your Streets of Rogue folder (the folder with
   the game exe). Steam: right click game, Manage, Browse local files.
   You should end up with winhttp.dll and a BepInEx folder next to the
   exe, and BepInEx/plugins/SorLlmNpc.dll inside it. BepInEx is
   included, no separate download.
   Steam Deck / Linux (Proton): winhttp.dll is Windows x64, so add
   this to the game's Steam launch options or BepInEx will not load:
   WINEDLLOVERRIDES="winhttp=n,b" %command%
2. Pick a model provider (next section) and set it up.
3. Launch the game, start a local single-player run.
4. Walk up to any NPC, interact, pick Chat. Type, hit Enter or Send.
   Escape or Close exits. The world stays live while you talk.

## Model Provider - Required, Pick One
The mod needs a language model. Nothing works without one.

Option A, Ollama (free, local, default):
1. Install Ollama from ollama.com, then run: ollama pull qwen3:4b
2. Keep Ollama running while you play.
3. Default config already points at it. No key needed.

Option B, OpenRouter (cloud, costs money per reply):
1. Get an API key from openrouter.ai. You pay for your own usage.
2. Edit the included config at
   BepInEx/config/com.jovani.sorllmnpc.cfg:
   [Provider]
   Type = openrouter
   OpenRouterKey = your key here
   OpenRouterModel = deepseek/deepseek-chat
3. The config ships in place with a blank key and debug off.
   Extract and play. Do not share your cfg after adding a key.
   Upgrading: extracting overwrites your existing cfg, so back
   up your key first.

## What It Does
- Chat option on NPC interactions, vanilla speech bubbles and menus.
  The only custom UI is a chat log overlay (quote key / F7 toggle;
  in chat the quote key only toggles when the input box is empty,
  so typing quotes mid-message works normally).
- Every NPC gets a hidden personality: traits, likes, dislikes,
  morals, stubbornness, a voice grounded in vanilla class dialogue.
  Relationship moves with conversation and syncs to the vanilla
  relationship system. NPCs remember conversations on their sheet.
- Negotiation is real: haggle exact prices for services, ask for a
  percent discount on one specific thing, buy items out of an NPC's
  inventory. Trades move nothing until you press the Confirm Trade
  button in their interaction menu.
- NPCs can act: follow, hire, flee, attack, break objects, steal
  from containers, unlock and lockpick, grab items, give and receive,
  hack (Hacker), buy a round (Bartender), cause a ruckus (Hobo),
  shakedown (Mafia/Gangbanger), threaten, leave town, and more.
  Persuasion, relationship, and character decide whether they agree.
- Queued multi-step asks execute in order and verify each step
  actually happened before claiming success.

## Controls
- Chat: interact with an NPC, pick Chat, type, Enter sends.
- Trade: agree a price in chat, then press Confirm Trade in the
  NPC's interaction menu. Nothing moves before that click.
- !log <note> in chat saves a bug note to BepInEx/LogOutput.log
  without the NPC reacting to it.
- Amount dropping QoL (single player): alt-click drops half a stack,
  shift+right-click drops 1. Toggle in config under [QoL].

## Config
BepInEx/config/com.jovani.sorllmnpc.cfg, included in the release
zip with debug off and a blank key.
Provider type, OpenRouter key and model, Ollama URL and model,
player gender, amount dropping.
Debug features are OFF by default in this release. To re-enable:
[Debug] Menu = true turns on the F8 overlay, F9 debug room, and
!debug commands. VerboseLogging = true restores hyper-extensive
diagnostic logging. NoWithdrawal and DumpDialogue are debug-only
options, off by default.
Upgrading from a debug build: your existing cfg keeps its old values,
so set Menu, VerboseLogging, NoWithdrawal, and DumpDialogue to false
yourself if you want release behavior. Do not delete the cfg unless
you have your OpenRouter key saved elsewhere.

## Known Limitations
- Single player only. Multiplayer is untested and unsupported.
- Reply quality depends entirely on the model. Small local models
  are dumber and fail output format more often. Failed parses retry,
  and repeated failure ends the chat in character.
- NPCs can refuse, counteroffer, lie about prices, or misunderstand
  vague targets. That is the design, not a bug. Name exact items
  and people when it matters.
- Sheet identity is class plus name. Two NPCs sharing both can share
  a memory sheet.
- No heal verb, no surrender negotiation, no NPC-to-NPC gossip yet.
- The v0.5.48 trade fix (stackable items like Keys) and the heavy
  dialogue tuning are in this build but had limited live playtest
  before release. Report what breaks with !log notes.

## Troubleshooting
- No Chat button: BepInEx did not load. Check winhttp.dll sits next
  to the game exe and BepInEx/LogOutput.log exists after launch.
  The log should contain: SOR LLM NPC version=1.0.1 loaded.
- NPCs never reply: provider is down. Ollama not running, model not
  pulled (ollama list), or OpenRouter key/model wrong in cfg.
- Replies are nonsense: try a stronger model. Local qwen3:4b is the
  floor, not the ceiling.

## Credits
Made by Jovani, built with Muse (AI pair programming) over December
2026, with external AI audits along the way. Streets of Rogue is by
Matt Dabrowski / tinyBuild. This is an unofficial fan mod, not
affiliated with the developer. BepInEx, Harmony, HarmonyX, MonoMod, Mono.Cecil, and
UnityDoorstop (winhttp.dll) are included unmodified under their
own licenses. Full texts: THIRD-PARTY-LICENSES.txt in this zip.
