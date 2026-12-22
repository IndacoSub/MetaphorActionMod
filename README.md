# Metaphor Action Mod

A Reloaded II mod for the Xbox PC edition of **Metaphor: ReFantazio** (2024). The base mod keeps eligible attacks from the party leader from exhausting an enemy’s stun gauge, so the enemy can continue fighting on the field. Optional add-ons control damage, enemy-triggered Squad Battles, and the opacity of the Tab menu.

| Module | What it changes |
| --- | --- |
| **Metaphor Action Mod** | Preserves a positive stun gauge on eligible leader attacks. Requires Shared Hooks and provides the hooks for the add-ons. |
| **Personal Damage** | Caps eligible leader attacks at 1 HP per hit. |
| **Companion Damage** | Prevents stun from eligible companion attacks and caps their damage at 0 HP (default) or 1 HP per hit. Companions can still play their attack animations. |
| **Squad Battle Ambushes** | Offers **Default** for the game rules, **Never** (the add-on default) to suppress eligible automatic ambushes, or **Always** to allow ambushes from eligible weak enemies too. |
| **Menu Opacity** | Scales supported sprites in the Tab menu, including the dungeon backdrop. Defaults to 30% of the original opacity. The slider ranges from 15% to 100%. |

>**AI-assisted development.** Artificial Intelligence was used throughout the project, contributing to the writing and revision of code, tools, and documentation.

## Compatibility

Gameplay observations cover Xbox PC x64 package `1.0.134.0` with Reloaded II `1.31.0`. The mod verifies the loaded image and locates the active field objects automatically. The executable on disk stays intact.

Steam and other builds are unverified, and support for other stores/platforms is **NOT planned**.

See the [gameplay test results](#gameplay-test-results) for coverage of individual settings.

## Install with Reloaded II

1. Set up Reloaded II for the Xbox PC installation of `METAPHOR.exe` and install the Reloaded Universal Shared Hooks dependency (`reloaded.sharedlib.hooks`). [Reloaded II](https://github.com/Reloaded-Project/Reloaded-II) · [Shared Hooks](https://github.com/Sewer56/Reloaded.SharedLib.Hooks.ReloadedII/releases/latest)
2. With the game and loader closed, open the ZIP page and click **Download raw file**. Extract it and copy the five `indacosub.metaphor.fieldcombat*` folders directly into Reloaded II’s `Mods` directory. Each folder should contain its own `ModConfig.json`. Find the directory in **Mod Loader Settings → Open Config File** under `ModConfigDirectory`. [Download Metaphor Action Mod 0.1.18](release/Metaphor-Action-Mod-0.1.18.zip) · [Manual installation in Reloaded II](https://reloaded-project.github.io/Reloaded-II/FAQ/#how-can-i-install-mods-manually)
3. Select Metaphor in Reloaded II, open **Configure Mods**, and enable **Metaphor Action Mod** and the add-ons you want. The mod IDs are compatible with earlier packages. If you have an older experimental package installed, clear the checkboxes for **Live Menu** and **Hide Minimap Enemies**.
4. Open **Configure Mod** for **Companion Damage**, **Squad Battle Ambushes**, or **Menu Opacity** to change its settings. Click **Save** and start the game. Existing menu opacity values from 0% through 14% are read as 15%. A value of 100% uses the original opacity.
5. Launch Metaphor using your Reloaded II setup. With an Xbox `.asi` bootstrapper already configured, start the game from the Xbox app and Reloaded II loads the enabled mods. If Reloaded II shows a `[SYS]` row for the running game instead, select it under **Processes** and click **Inject**. `[RLD]` means the loader is already present. [Reloaded II process controls](https://github.com/Reloaded-Project/Reloaded-II/blob/1.31.0/source/Reloaded.Mod.Launcher/Pages/BaseSubpages/ApplicationPage.xaml#L149-L194)

The Reloaded II console prints `Active:` for the base and damage hooks, `Squad Battle ambush mode:` for the selected ambush rules, and `Ready: opacity configured` for the opacity setting. Look for `VISUAL native_applied` after opening Tab to confirm which sprites changed. Reloaded stores session logs under `%APPDATA%\Reloaded-Mod-Loader-II\Logs`. If a module reports `Inactive:`, include its startup lines and the game and loader versions in your issue report. To undo an add-on, clear its checkbox and restart the game.

## Build and test

Run these commands from the repository root with the .NET 8 SDK and Python 3.10 or later. The tests use simulated game memory and run without a game installation.

```powershell
dotnet test tests/Metaphor.FieldCombat.Tests.csproj -c Release
python -m pip install keystone-engine==0.9.2 unicorn==2.1.4
python tests/test_gauge.py
dotnet msbuild mod/Metaphor.FieldCombat.csproj -restore -t:Package -p:Configuration=Release
```

The package target writes `artifacts/Metaphor-Action-Mod-<version>.zip`. GitHub Actions runs the tests on Windows and checks the ZIP contents. The same ZIP is available under **Artifacts** when GitHub has storage available. [Build workflow](.github/workflows/build.yml)

## Native functions and call paths

The addresses are relative virtual addresses (RVAs) in the loaded `METAPHOR.exe` on Xbox PC x64 package `1.0.134.0`. These offsets are stable across launches of that build. For a module base of `0x140000000`, `+0x65D810` resolves to `0x14065D810`. The module base and individual actor addresses are resolved at runtime. Offsets such as `[target+0x36E0]` refer to fields inside the current object.

### From a field attack to HP loss

Leader and companion attacks observed on the field shared the following call stack, shown from caller to callee.

```text
+0x65D7B3  field hit dispatcher
  +0x65D7F1  call [target vtable+0x1D0], return to +0x65D7F7
    +0x65D810  enemy field hit handler
      +0x65DBB0  call [target vtable+0x68], HP setter
        +0x662380  setter for the sampled enemy
```

The enemy hit handler receives the target in `RCX` and the attacker in `RDX`, then holds them in `RDI` and `R14`. The table follows the original instructions within that handler.

| Point | What the game does |
| --- | --- |
| `+0x65D872`, `+0x65D87F` | Checks the attacker. The first check requires the dword at `+0xA08` to be zero. The second accepts values 1 or 2 at `+0x3168`. A rejected hit takes the existing exit at `+0x65E669`. |
| `+0x65D893` | Reads HP from the target’s vtable slot `+0x70` and checks whether the target is still alive. |
| `+0x65DAB4` | Subtracts the hit’s stun damage and stores the remaining gauge before choosing HP damage. |
| `+0x65DB5D` | Selects a damage branch. One reloads the incoming damage at `+0x65DB78`. The other reads current HP and can raise the selected damage to match it, producing a lethal hit. |
| `+0x65DB7E` to `+0x65DB8C` | Joins the two damage branches, caps the selected value using a value from vtable slot `+0x60`, and stores the result from `EBX` at `[RBP+0x100]`. The exact meaning of the slot `+0x60` return value remains unconfirmed. |
| `+0x65DB98` to `+0x65DBB9` | Reads current HP, subtracts at most that much HP, calls the setter in vtable slot `+0x68`, and reads the new value back. The setter resolved to `+0x662380` for the enemy traced. |

The selected damage at the store and the actual HP loss can differ. In one field trace the selected damage was 351 and the enemy had 185 HP left. The HP setter received zero, a loss of 185 HP. The routine checks its death flag at `+0x65DD02`. A sampled lethal hit then took the path `+0x65F500 → +0x661330 → +0x661280 → +0x6BA730`.

### Stun gauge and the encounter sequence

The game stores the remaining stun gauge at `[target+0x36E0]`. At `+0x65DAB4` it subtracts the stun damage in `EDX` and writes the result at `+0x65DAB6`. The check at `+0x65DAD4` sends a positive result to `+0x65DB08`. An exhausted gauge takes the other path, sets a temporary flag and `SIL`, and updates the gauge and related fields.

After HP is applied, `+0x65DBCA` checks `SIL`. If the flag is set and the target is alive, the call at `+0x65DBD6` goes to `+0x6D9990` and stores its result in `[RSP+0x31]`. Later code copies the stun state into the event data before the call at `+0x65DCF2` to `+0x6EEF30`. Which function starts the visible prompt and slowdown remains unverified.

For an eligible leader hit that would exhaust a positive gauge, the hook sets the minuend in `EAX` to `EDX + 1`. The game’s subtraction leaves one point and takes its positive-gauge branch. Hits that already leave the gauge positive pass through the original calculation. [Gauge hook](mod/GaugeHook.asm)

### How attackers and targets are identified

Two field routines, the input-lock reader at `+0x8E7080` and the enemy-facing reader at `+0x8E6F10`, resolve the same global at `+0x3119FF0`. It points to the current `fldWorld`. The unit manager is at `[fldWorld+0x20]` and its first pointer is the current leader. Fields `+0x58` and `+0x60` bound the companion pointer list. The equivalent enemy list uses `+0x18` and `+0x20`, as seen in the loops at `+0x697216` and `+0x6975F6`.

| Actor | Evidence used for filtering |
| --- | --- |
| Leader | The attacker equals the leader pointer in the current manager. The leader observed in the Xbox trace was `fldPlayer`, with vtable at `+0x19B1B18`. |
| Companion | The attacker appears in the current manager’s companion list, has the verified `fldMember` vtable at `+0x19B10A8`, and carries kind 2 at `+0x3168`. The call must also return to the verified field dispatch at `+0x65D7F7`. |
| Enemy | The target has the verified `fldEnemy` vtable at `+0x19B0A78`. |

The filter reads the current pointers on each hit, so it follows area changes and the current roster. An empty list produces no companion match. The scan accepts a verified span of up to 64 pointers and checks only the entries present. A scripted hit using this same field dispatch can receive the cap. If an early story sequence requires an unrestricted companion attack, disable Companion Damage in **Configure Mods** and restart the game. [Leader filter](mod/LeaderHit.asm) · [Companion filter](mod/MemberHit.asm)

### Where the damage caps apply

**Personal Damage** changes a positive, eligible leader hit to at most 1 HP at `+0x65DB8C`, after both damage branches have joined and before the original store. Normal HP subtraction and the HP setter follow. A hit can still defeat an enemy with 1 HP remaining.

**Companion Damage at 0 HP** makes the game take its own early exit at `+0x65E669` from the guard at `+0x65D872`. That happens before any gauge or HP change. The companion may still swing because the animation has already led into the hit dispatch.

**Companion Damage at 1 HP** applies its cap at the same damage store used by Personal Damage. For a target with a positive gauge, the stun hook offsets the original subtraction to preserve the gauge. If the gauge is already exhausted, the original early exit blocks the hit. [Damage store hook](mod/PersonalDamage/DamageHook.asm) · [Companion guard](mod/CompanionDamage/CompanionHook.asm)

Reloaded II loads each optional add-on separately. The base mod owns the guard, gauge and damage hooks. Each add-on uses the shared settings controller to select a policy, and the native hooks read the resulting policy word. The two add-ons can be enabled in combination because they share the hook at the damage store. [Settings interface](mod/Api/IFieldCombatSettings.cs) · [Hook and policy setup](mod/Mod.cs)

### Hits on the leader and Squad Battle ambushes

The sampled enemy hit called slot `+0x1D0` on the **player** vtable at `+0x19B1B18`. The virtual call at `+0x68150E` returned to `+0x681514`. The following path joins the sampled call with the original action-queue branch verified in the game code.

```text
+0x68150E  call [player vtable+0x1D0], return to +0x681514
  +0x6815A0  player field hit handler
    +0x6817FE  call to request action 0x41 when BL is set
      +0x603610  action queue routine
```

| Point | What the game or the add-on does |
| --- | --- |
| `+0x6815AF` through `+0x6815DA` | Checks the attacker’s state at `+0xA08`, requires actor kind 3 at `+0x3168`, and reads the leader’s HP. A rejection takes the exit at `+0x681A2A`. |
| `+0x6816B8` | The mod checks the current leader and confirms that the attacker is in the current enemy list. It reads the category the game computed in `R13B` and preserves the other eligibility checks. **Always** overrides a category rejection for eligible hits. **Never** clears `BL` on eligible hits that would trigger an ambush. |
| `+0x6816D4` | The original fallback for a field rule rejection or an already active encounter action. The precheck log distinguishes which of the two branches reached it. |
| `+0x6816E4`, `+0x6816F9`, `+0x681700` | Both overrides take the game’s zero field HP charge for a hit treated as an ambush. The original code calculates the resulting HP and calls the setter in virtual slot `+0x68`. |
| `+0x6817D3` | The game tests `BL`. With it set, the routine stores encounter kind 2 and the attacker in the record at `[leader+0x54D8]`, then requests action `0x41`. With it clear, the original field reaction path is available. |
| `+0x649590`, `+0x19AF780` | The first RVA is the original action array getter. Before changing the result, the mod checks the action array bounds and the `fldCharaAct_Encount` object for index `0x41` against the vtable at the second RVA. |

**Default** uses the original encounter decision. The add-on’s scope is the enemy-hit decision on the field. Voluntary entry with **V** and story transitions use separate routes. When an override happens, Reloaded logs `ENCOUNTER forced` or `ENCOUNTER redirected` with the original caller’s return address. [Encounter validation](mod/Baseline.cs) · [Encounter hook](mod/NoForcedSquadBattle/ForcedEncounterHook.asm)

### Squad Battle uses a separate HP calculation

The turn-based HP calculation sampled in Squad Battle adds the signed HP change at `+0x3E387F` with `add edx,[rcx+0x0C]`. The following `cmovns ebx,edx` selects the computed value when the sum is nonnegative. The field hooks sit in the overworld routine at `+0x65D810`.

Two Xbox PC samples with the field guard installed observed two turn calculations each and zero entries into the field routine. The damaging changes were 398 to 166 HP and 398 to 168 HP. The second matched the displayed 230 damage. The correspondence between the first sample and its on-screen damage value remains unconfirmed.

### Tab menu rendering and opacity

The scene root slot is `+0x3119E28`. The mod follows the scene machine at `[root+0x10]` and its current scene at `[machine+0x10]`. It verifies the native type `fldScene_Camp` and its update method at `+0x5F1290` before applying opacity. The internal name `Camp` refers to the field menu opened with **Tab**.

| Native render step | Role |
| --- | --- |
| `+0x15A7D07` | The animation evaluator selects the opacity from the animation data and stores it in the word at `[RSP+0x24]`. |
| `+0x15A7F21` | The native hook reads the atlas, animation, part, and part type. It substitutes the scaled alpha in that word only for recognized Tab sprites of drawable type 1, with masks and parent nodes retaining their original values. |
| `+0x15A804C`, `+0x15A80A2`, `+0x15A8300` | The three verified setter paths consume the evaluated part opacity. The hook runs before these paths, including for sprites without a registered draw callback. |

The integer alpha calculation is `(original * percent + 50) / 100`. If the native site is unavailable, the mod looks for a draw callback with the original `SSAppRenderArg` signature and a verified primary vtable. That fallback scales the four vertex alpha bytes in a temporary copy of a validated stack argument for a recognized Tab part. [Renderer checks](mod/UiRenderBaseline.cs) · [Opacity hook](mod/MenuOpacity/UiPartOpacity.asm)

### Startup checks

The loader checks the x64 image and its size, the original instructions around each site, and that two independent field readers resolve the same writable world slot. It verifies the enemy’s virtual call table and, for companion filtering, the member type and field dispatch. The checks run against the loaded game. A game update can move an address or change an instruction, so the mod only activates an affected hook after the relevant checks pass. [Compatibility checks](mod/Baseline.cs) · [Hook lifecycle](mod/HookSession.cs)

## Gameplay test results

| Gameplay check on Xbox PC | Observed result |
| --- | --- |
| Leader with Personal Damage and base stun prevention | 32 hits each removed 1 HP. At the HP calculation the gauge was positive and `SIL` was zero. |
| Companion Damage at 0 HP | Both observed attacks reached the guard’s early exit. The two enemies stayed at 408 and 192 HP, respectively, and their stun gauges stayed at 1. |
| Companion Damage at 1 HP | The damage cap and gauge preservation passed x64 emulation. This setting remains to be verified in live Xbox PC combat. |
| Ambushes on Always | Three enemy types triggered a Squad Battle. All three overrides recorded the return address `+0x681514`. |
| Ambushes on Never | The override passed x64 emulation. The sampled Xbox PC hits already failed the game’s category check. A live test against a foe that would otherwise force a Squad Battle is pending. |
| Menu Opacity | The Tab menu was visibly translucent at 50%. The dungeon backdrop’s alpha changed from 255 to 128 at 50%, and from 255 to 38 in a later 15% session. |

The build tests cover incompatible images, hook activation and recovery, party and target filtering, configuration, and the native register and memory changes for each policy. Testing the remaining ambush modes, manual entry with [V] and early scripted fights across a full playthrough is still open. [Tests](tests/)

## Roadmap

- **Live Menu.** Keep enemies moving and able to hit the leader while Tab is open. The menu should retain control of the player’s inputs. Close it when the leader loses HP, and close it before an enemy-triggered Squad Battle while **Always** is active, including an ambush that charges zero field HP.
- **Hide enemy minimap markers.** Identify ordinary enemy icons so the filter can hide them while preserving objectives, items, the player, and other markers.
- **Disable manual Squad Battle entry.** Add a separate toggle for **[V]* and the equivalent controller command. Scripted and story encounters and enemy ambushes keep their own rules.

## Credits

The mod uses Reloaded II and Shared Hooks. The field actor research in Metaphor Accessibility and the unit manager definitions in Resonant helped identify the structures that were verified on Xbox PC. [Metaphor Accessibility](https://github.com/Sour-Dev-Home/metaphor-accessibility) · [Resonant unit manager](https://github.com/NM-20/Resonant/blob/6b90020b2a99175e25ea7cfc0ae2dc4efc987c89/program/app/field/new/unit/fldUnitManager.h)

## License

This mod, or suite of mods, is licensed under the [ISC License](LICENSE).