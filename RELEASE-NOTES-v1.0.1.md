# SOR LLM NPC v1.0.1

Streets of Rogue mod: talk to NPCs in plain language. They answer in
character, remember you, negotiate, and can act on what you agree.

## Install
1. Download SorLlmNpc-v1.0.1.zip below.
2. Extract it into your Streets of Rogue folder (the folder with the
   game exe). BepInEx is included, no separate download.
   Steam Deck / Linux (Proton): add this to the game's Steam launch
   options or BepInEx will not load:
   WINEDLLOVERRIDES="winhttp=n,b" %command%
3. Pick a model provider and set it up (below).
4. Launch, start a local single-player run, walk up to an NPC,
   interact, pick Chat.

## Model provider - required, pick one (BYOK)
Option A, Ollama (free, local, default): install Ollama from
ollama.com, run `ollama pull qwen3:4b`, keep it running while you
play. No key needed.

Option B, OpenRouter (cloud, you pay for your own usage): get a key
from openrouter.ai, then edit the included config at
BepInEx/config/com.jovani.sorllmnpc.cfg (ships in place, blank key,
debug off; extracting over an old install overwrites your cfg, so
back up your key first) and set Type = openrouter,
your OpenRouterKey, and OpenRouterModel = deepseek/deepseek-chat.
Never share your cfg after adding a key. There is no shared or
built-in key; every player uses their own provider.

## Features
- Chat on NPC interactions, vanilla speech bubbles and menus; the
  only custom UI is a chat log overlay (quote key / F7).
- Every NPC has a hidden personality: traits, likes, dislikes,
  morals, stubbornness, a voice grounded in vanilla class dialogue.
  Relationship moves with conversation and syncs to vanilla.
  NPCs remember conversations on their sheet.
- Real negotiation: haggle exact prices, percent discount on one
  specific thing, buy items out of an NPC's inventory. Trades move
  nothing until you press Confirm Trade in their interaction menu.
- NPCs can act: follow, hire, flee, attack, break objects, steal,
  unlock and lockpick, grab, give and receive, hack, buy a round,
  cause a ruckus, shakedown, threaten, leave town, and more.
- Queued multi-step asks execute in order and verify each step.

## Known limitations
- Single player only.
- Reply quality depends on the model; small local models are dumber.
- Sheet identity is class plus name; duplicates can share a sheet.
- No heal verb, no surrender negotiation, no NPC-to-NPC gossip yet.

Made by Jovani, built with Muse (AI pair programming), external AI
audits along the way. Unofficial fan mod, not affiliated with
Matt Dabrowski / tinyBuild. Third-party licenses in the zip.
