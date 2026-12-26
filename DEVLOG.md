# SorLlmNpc Dev Log

## 2026-12-12 to 2026-12-13, foundation
Built the chat loop, character sheets, verb queue, hover IDs, debug room, and quick launch. 115 builds across two days. Main lesson: iteration speed without verification ships false successes. NPC voice started dramatic and polarized, wrong for Streets of Rogue.

## 2026-12-16, hardening
Queue execution made sequential with completion checks instead of timers. Audits v7-v9. Prompt batch testing. Custom UI rejected by owner: vanilla UI only, permanently. Debug room overlap reduced.

## 2026-12-19, voice and interaction
v0.5.26/27 broke completely from -debug in the BepInPlugin version string. Rule created: numeric version only.
v0.5.28 confirmed hover ID and debug labeling.
Audit v10 found voice collapse, relationship ratchet, false attack successes. Vanilla dialogue is one flat line, 4-12 words.
v0.5.29 inverted the prompt to flat plain voice, relationship default 0, hint means talk. Voice fixed, relationship went flat zero.
v0.5.30 added exact-price haggle. Playtest broke interaction after any bartering, E did nothing.
v0.5.31 root-caused interaction break: interactingAgent leak plus refresh window expiring while patches blocked Update. Fixed save/restore and 2-frame refresh. Hack without hire added.
Audit pack v11 assembled with everything in one zip, blank key only.
External audit findings applied in v0.5.32: BuyRound restore, hack registry, bribe clear, haggle floors, hire/ruckus/gohere/shakedown verbs.
v0.5.32 playtest: interaction restored 18/18, voice flat, zero errors, new verbs mostly untested, convincing swung too tough, trade deadlock and invented pricing exposed.

## 2026-12-20, escalation ladder and verification
Owner set a coding escalation ladder: Muse first, Flash peer review, Hydrogen, Helium top tier. Mandatory review triggers for risky categories because Muse confidence is unreliable. Free Gemini API pools are independent per model, about 20 requests a day each for Helium, Hydrogen, and Flash models.
Helium full audit via API: 21 findings, including shakedown never moving the NPC, concurrent queue static clobbering, target ID resolver bugs, hack supersede wiping the new hack, and receive amount root cause.
ClassAction design brainstormed: universal classaction verb, per-class prompt blocks with vanilla dialogue examples and only applicable actions, individual sheets on top, registry validation, vanilla button execution. Spec in CLASSACTION-SPEC.md, not built.
v0.5.33 added execution verification and log rework: before/after StateSnapshot per queue step, EXEC-VERIFY verdict lines, QUEUE-SUMMARY counts. Intent: no success claimed without observed state change, and playtest logs readable in minutes instead of thousands of lines.
Audit pack v12 assembled for manual Helium verification, no API. Owner verifies Muse work manually with Helium app tank.
Manual Helium audit of v0.5.33 found verdicts unsafe. v0.5.34 fixed the Task A verification bugs, Flash peer review caught retry-unresolved logging and grab verb check, v0.5.35 built clean. Live verdicts unplaytested, 21 prior Helium findings still live. Audit pack v13 assembled Dec 21, 2026 because v12 still held v0.5.33 source.

## Integration process
Owner playtests and reports bugs with log notes. Muse fixes, builds debug zip, owner installs and retests. External auditors review packs; findings are cherry-picked and verified against source before applying, never swapped wholesale. Accuracy over speed, silent iterations on go-ahead, finished version shown.

## v0.5.46-debug Dec 26, 2026 empty containers/NPC inventory fix
- Playtest on v0.5.45: debug trash/chest/safes empty, NPC inventories empty except Key+SafeCombination.
- Root cause from live LogOutput.log: chest/trash fill ran same frame as spawnObjectReal, objectInvDatabase still null (assigned in ObjectReal.RecycleStart2 after yield return null), fill skipped 6/6. Safes were never filled in code at all. NPC vanilla loot comes from InvDatabase.FillAgent(), called by LoadLevel during level gen, never for debug-spawned agents.
- Fix: container fill deferred into DebugRoomKeys coroutine (1s after spawn, database assigned), chest/trash/safe each get exactly one item (safe pool money/valuables). Debug NPCs with empty inventory get inventory.FillAgent() before keys are given.
- Build clean 0 warnings 0 errors, dll 286,720 bytes, zip SorLlmNpc-v0.5.46-debug.zip 754,224 bytes, 27 entries, no cfg, dll md5 matched in zip, dropped in the release folder.

## v0.5.47-debug Dec 26, 2026 heavy dialogue tuning from !log
- Owner reversed tired-of-tuning: "Heavy tuning, pay attention to !log". Read all 42 exchanges in LogOutput.log, not just notes. Five !log notes: hacker runs back after hacking; shopkeeper nonsensical/stupid; thief robotic/foreign; thief unsure traits/stiff/unalive; hobo indiscriminate asshole. Plus final chat "!bad responces, need personality".
- Evidence: identical greeting from two NPCs ("Slow. You buying or just standing there?"), "kid" on every scientist line, rent invented four turns running by a hobo, thief restating "Twenty or nothing" while offers improved 10 to 15 to 18, hobo answering "eat shit" with "What do you want. I am busy working." twice.
- Root causes in prompt: 4-12 words one sentence flat rule, one trait at most, hook mention rarely, voice keep subtle, examples all one voice, temperature 0.5, exact-repeat-only retry.
- Changes: personality section rewritten (specific person, traits together, class flavor cues, voice committed, hook colors mood), reply 5-18 words one-two sentences with contractions/fragments/questions, refusal as conversation with counter/condition/lead, stranger hostility calibrated down, anti-template and anti-contradiction rules, examples replaced with varied voices marked format-only, TraitCue expanded to all traits, ClassCue added, voices/hooks pools strengthened, temperature 0.85 OpenRouter with frequency/presence penalties, 0.8 Ollama, near-duplicate reply retry at 0.6 word similarity.
- Hacker: WasFollowing captured at hack registration, follow restored after hack; non-following hacker re-anchored at hack site (startingPosition/originalLocation/assignedPos/startingAngle, runBack/goBack cleared) so GoalIdle/GoalGuard no longer path home.
- Build clean 0 warnings 0 errors, dll 304,128 bytes, zip SorLlmNpc-v0.5.47-debug.zip 759,634 bytes, 27 entries, no cfg, dll md5 matched in zip, dropped in the release folder. Flash peer-check attempted twice, Gemini 503 both times, review still owed.

## v0.5.48-debug Dec 26, 2026 external audit fixes + vanilla personality priority
- Critical trade duplication fixed: ConfirmPendingTrade verified InvItemList.Contains(added), but vanilla InvDatabase.AddItem merges stackables into the existing stack and returns the uninserted object, false rollback + free item (root cause of first Key trade failure). Now snapshots player matching stack count/contents before AddItem and verifies delta after, TRADE-TRANSFER log line. Rollback restores exact before-balances. PendingTrade stores ItemCountSnapshot, quantity drift cancels.
- Prompt: haggle:unlock example replaced with haggle:key; landlord/rent scrubbed from examples and Hooks; flat examples aligned; Verb meanings deduped into one const; dense decision paragraph split. Repetition penalties dialed back: OpenRouter frequency 0.15 presence 0.1, Ollama repeat_penalty 1.1, temperature unchanged.
- Retry: hint is a separate AskModel/PromptBuilder parameter, playerText never mutated, no suffix stacking, no duplicated Player line. ReplySimilarity stopword-filtered with 5 content-word floor.
- Hacker: RegisterActiveHack updates WasFollowing/PrevEmployer/PrevCommander on re-registration; RestoreActiveHack skips dead/zombified/prisoner/disappeared and skips re-anchoring on floor change, superseded, or guard/patrol post (defaultGoal Guard/Patrol or patrolNum>0).
- DebugRoomKeys captures level key before 1s wait and aborts fill/keys if floor changed.
- Owner correction: keep examples, vanilla prioritized at personality level. VanillaVoiceLines(class) injects vanilla dialogue per class into personality section (bartender/shopkeeper/thief/hacker/cop/doctor/hobo/gang/mobster/soldier/gorilla/slavemaster/guard/clerk/scientist lines from official wiki quotes); example replies swapped to vanilla lines where equivalent exists, invented format examples remain only where vanilla has none.
- Build clean 0 warnings 0 errors with project dotnet-sdk 8.0.428, dll 315,392 bytes md5 6d9538db8e684bfe0604548a12c71472, zip SorLlmNpc-v0.5.48-debug.zip 763,025 bytes, 27 entries, no cfg, dll md5 matched in zip, dropped in the release folder.

## v1.0.0 RELEASE Dec 26, 2026 shipped
- Owner: "Lets just ship it." Release packaging from v0.5.48 (audit fixes, heavy dialogue tuning, vanilla personality priority).
- Version 1.0.0, plugin name "SOR LLM NPC" (Debug dropped), boot log line "SOR LLM NPC version=1.0.0 loaded" always printed, verbose BOOT line version=1.0.0.
- Release defaults OFF: Debug Menu (F8 overlay, F9 debug room, !debug commands), VerboseLogging, NoWithdrawal, DumpDialogue. AutoDebugRoom was already false; quick-launch arg now also requires Debug Menu on. AmountDropping stays on. Existing cfg files keep old values, README tells upgraders to flip the four debug values to false manually and not delete cfg with their key.
- README rewritten for release: install (BepInEx included), Ollama default route, OpenRouter route with blank-key template at config-template/com.jovani.sorllmnpc.cfg, controls (!log, Confirm Trade), known limitations, accurate credits (Jovani, built with Muse, external AI audits, unofficial fan mod).
- Package SorLlmNpc-v1.0.0.zip: 754,232 bytes, 27 entries, SHA-256 eb984fc60fd006bb60a67025948d5ab598c32e117779467fe4db09bd8c9467b5. Contents: README.txt, doorstop_config.ini, winhttp.dll, BepInEx/core, BepInEx/plugins/SorLlmNpc.dll (315,392 bytes, md5 2424ae8148b417fa5a68563e91400424 matched in zip), config-template blank-key cfg. No debug launcher, no real cfg. Secret scan clean (only README placeholder text). Build clean 0 warnings 0 errors. Dropped in the release folder.
- Known at ship: v0.5.48 stackable-trade fix and heavy tuning had limited live playtest, Flash peer review still owed (Gemini 503s), sheet identity collisions, no heal/surrender/gossip, single player only.

## v1.0.1 RELEASE Dec 26, 2026 packaging-audit tightening
- External packaging audit of v1.0.0 addressed: THIRD-PARTY-LICENSES.txt added with full texts (BepInEx/Harmony/HarmonyX/MonoMod/Mono.Cecil MIT, UnityDoorstop LGPL-2.1, verified from upstream repos); BepInEx/core .xml doc files removed; README Steam Deck/Proton WINEDLLOVERRIDES note added.
- OpenRouterModel default deepseek/deepseek-chat confirmed consistent in code, template, README.
- Quote/F7 overlay: quote toggle keypress no longer leaks into chat input (consumed when it toggles); in chat quote toggles only with empty input, mid-message quotes type normally; overlay hint now "' / F7 to hide".
- AskModel retry suffix confirmed separate retryHint parameter rendered as [RETRY NOTE], playerText never mutated.
- Package SorLlmNpc-v1.0.1.zip: 707,695 bytes, 22 entries, SHA-256 2cc5ae8cb99678e50fdada618f8afdbffd784dd6e0c9e469cad9baabe8ec7db6. Clean-extract smoke: no .xml, defaults false, blank key, boot string version=1.0.1, secret scan clean, winhttp.dll PE32+ x64. Build clean 0 warnings 0 errors. Dropped in the release folder.
- Live smoke test still his step: extract exact zip, boot line, buy stackable Key while holding one, duplicate-retry chat.
