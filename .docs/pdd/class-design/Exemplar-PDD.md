# Ninth Age — Exemplar Class Design PDD

**Status:** Draft class design — **levels 1–10 core spell decisions approved; not a runtime implementation specification**  
**Project:** Ninth Age  
**Last updated:** 2026-12-22  
**Scope:** Exemplar class fantasy, approved early core spells and Momentum rules, progression, provisional remaining capabilities and specialisations

### Shared stat and equipment contract

Use the [Character Stats and Progression PDD](../Character-Stats-and-Progression-PDD.md), [Combat System PDD](../Combat-System-PDD.md) and [Items, Equipment and Loot PDD](../Items-Equipment-and-Loot-PDD.md) for the direct Attack/Power, Defence, Resistance and Recovery catalogue and the Common/Uncommon/Rare equipment allowances. Class identity is expressed through authored base ability magnitudes, resource progression, talents, opportunity frequency and conversion efficiency rather than separate itemised hit/crit/haste ratings or passive avoidance. If this class uses Mana, ordinary substantive spells target 8–10% intrinsic Mana and the reference level-70 Mana split is 60% intrinsic/40% equipment. Intrinsic Recovery is class-authored by combat state; Injury Recovery has no intrinsic source. Active Dodge/Parry/Block use guaranteed eligible opportunities, not passive avoidance chances. Crit-specialised builds should not normally attain ~20% crit against contemporary targets until acquiring level-70 gear; exact conversion factors and rotation sustainability remain tuning. Existing class-specific mechanics and Cast Pressure rules remain distinct.

---

## 1. Authority and design status

This document is subordinate to the [Class Design PDD](../Class-Design-PDD.md) and must be read alongside the [Abilities and Talents PDD](../Abilities-and-Talents-PDD.md), [Combat System PDD](../Combat-System-PDD.md) and [Dungeon and Group Content PDD](../Dungeon-and-Group-Content-PDD.md).

**Established project direction:** Eight-class roster, class-first ability design, shared early baseline, progressively deeper gameplay, level-10 active specialisation with all three talent trees open, mid-to-late emphasis for major specialisation spells, ability replacement when useful, and avoiding class-mandatory group composition.

**Approved in this document:** The named level 1–10 core spells and their expressly specified mechanics in §4, plus Momentum generation and cost guidelines in §3. These decisions do **not** mean corresponding Unity spell assets or runtime behaviours have been implemented. **Still provisional:** Remaining capability proposals, class/specialisation assignments beyond the approved core spells, equipment restrictions, exact damage and buff magnitudes, ranges, cooldowns and other unspecified details. Do not invent missing mechanics from the preliminary capability matrix.

## 2. Identity and differentiation

The playable name Exemplar replaces Fighter and now denotes martial excellence, not a religious office. The established Eldani religious title is distinct; this does not rewrite cultural lore. Guardian, Battlemaster and Slayer remain the three specialisations. No knockback abilities or forced physical displacement are part of the class design.

An expert of mundane warfare: weapons, armour, discipline, positioning and awareness. No innate magic is required to justify any Exemplar ability.

**Design boundary:** Distinct from Votary conviction, Agent opportunism and Mystic spiritual practice. The former sacred Exemplar's nonmagical interception and protection concepts may inform this toolkit; Light magic belongs to Votary. Exemplars control the fight through learned martial proficiency and tactical opportunities.

## 3. Class mechanic and expected combat loop

**Momentum is the sole class-specific resource**, capped at **3**. Do not introduce Maneuver Points or another parallel class currency.

**Generation:** Only basic **melee auto-attacks** generate Momentum, and only on successful hits. Each qualifying hit generates `weapon swing time (seconds) / 3` Momentum. Track fractional Momentum internally rather than rounding each hit. Slower weapons grant more per hit, faster weapons less, for approximately equal generation per second. Blocked connections count as successful hits; misses, dodges and parries do not. **Spell/ability hits never generate Momentum**, including Swift Strike, Maim, Cleave and later Precise Strike.

**Historical Fighter cost tiers retained for Exemplar:**

| Momentum cost | Intended tier |
|---|---|
| 0 | Free utility or support abilities. |
| 1 | Basic/minor attacks and inexpensive tactical or defensive actions. |
| 2 | Strong attacks, control and higher-impact defensive actions. |
| 3 | Decisive attacks or high-impact control. |

The intended pacing is approximately one 3-Momentum expenditure per 8–10 seconds of sustained successful auto-attacking. This is a balance target, not a guarantee. Precise values for decay, cooldowns and effects remain open unless expressly set in §4.

**Combat loop:** Land melee auto-attacks to build Momentum, then trade that resource between offense and active defensive responses. Using Parry or Shield Block delays access to the more expensive offensive abilities; ability hits do not refund the expenditure.

## 4. Approved core spell catalogue — levels 1–10

The following spells are **class-wide**: Guardian, Battlemaster and Slayer all retain them. Costs, levels, effects and durations shown here are approved design decisions, **not** evidence of implemented Unity gameplay assets.

| Level | Spell | Momentum cost | Approved effect |
|---|---|---|---|
| 1 | **Swift Strike** | **1** | Deals melee damage. Later replaced by Precise Strike. |
| 1 | **Parry** | **1** | Active parry. |
| 2 | **Challenge** | **0** | Ranged taunt; increases the target's movement speed by **10%**. |
| 4 | **Maim** | **1** | Applies a bleed to the target. |
| 6 | **Clarion Cry** | **0** | Group melee-power buff lasting **1 hour**. |
| 8 | **Pommel Strike** | **2** | Stuns the target for **3 seconds**. |
| 10 | **Shield Block** | **1** | Active block. |
| 10 | **Cleave** | **2** | Damaging frontal-cone attack. |

**Future replacement:** **Precise Strike** replaces Swift Strike at a later, **undecided level**. Its exact effect and Momentum cost have not yet been specified; do not treat it as a separate concurrent class attack or assign an unlock level by inference.

**Not yet specified:** Attack and bleed magnitudes, bleed duration, Clarion Cry's melee-power amount, Parry/Shield Block timing windows and eligibility, exact cone dimensions, Challenge taunt/buff durations and ranged distance, individual cooldowns, GCD rules, weapon requirements and Precise Strike tuning. A 0-Momentum cost does not imply a 0-second cooldown.

**Remaining candidate core responsibilities, not approved named spells:** A cast interrupt, disarm, enemy damage reduction, physical-defence reduction, charge/controlled engagement, control resistance/removal, and other basic frontline threat tools. The existing capability matrix in §7 is provisional; it must not override the approved core taunt (Challenge), bleed (Maim) or area attack (Cleave). No additional spells should be silently created from these responsibilities.

## 5. Progression and talent development

**Early levels (pre-specialisation):** Swift Strike and active Parry at level 1 establish the offensive-versus-defensive Momentum trade-off. Challenge (level 2), Maim (level 4), Clarion Cry (level 6) and Pommel Strike (level 8) extend the base toolkit. Momentum generation comes solely from basic melee auto-attacks.

**Mid levels (from level 10 onward):** Shield Block and Cleave arrive at level 10, alongside the Guardian, Battlemaster or Slayer specialisation choice. Expand base maneuvers and weapon interactions; Guardian must establish a group tank kit by expected group levels.

**Late levels:** Complexity emerges through counterplay chains, threat control or repeated aggression. Some early training strikes can be replaced by mature variants.

At level 10 a player chooses an active specialisation, but talent points may be invested across all three trees. Class-wide abilities are learned at trainers, active-specialisation abilities are granted based on authored eligibility, and individual talents can grant or modify abilities as defined in the Abilities and Talents PDD. All three spec trees stay accessible; no default talent-only active loadout cap is assumed.

## 6. Proposed specialisations

| Specialisation | Candidate role | Theme | Mechanical direction |
|---|---|---|---|
| Guardian | Tank | Shield, interception, threat and hold position | Turns Momentum into protection and control; shield dependence requires a conscious equipment rule. |
| Battlemaster | Melee damage/control hybrid | Disarm, disruption and voluntary battlefield movement | Turns openings into tactical disruption and high-value attacks; no assumed two-handed lock yet. |
| Slayer | Melee damage | Escalating aggression, bleed and dual-wield candidate | Turns pressure into offensive chaining; dual wield remains a candidate, not obligatory baseline. |

These are roles and design themes, **not** fixed eligibility or complete ability inventories. Any role marked tentative needs a tested tank/healer/damage toolkit before being advertised as group-ready.

## 7. Provisional capability allocation

**Coverage status:** This is preliminary cross-class capability planning, **not** a second approved spell list. The named level 1–10 core spell decisions in §4 take precedence where they differ from the older matrix. Knockback abilities are excluded across the roster.

The following transposes the Exemplar column of the cross-class [capability matrix](../Class-Design-PDD.md#21-preliminary-cross-class-capability-matrix-2026-10-14), amended to recognise the approved spells. **Core** denotes either an approved spell capability in §4 or a remaining candidate for the base class; **specialisation/talent** means candidate access through at least one spec or talent (not all specs); **not proposed** is not a permanent ban.

### Crowd control and debuffs

| Placement | Capabilities |
|---|---|
| **Core class** | Stun (Pommel Strike), Taunt (Challenge), Interrupt casting (candidate), Disarm (candidate), Reduce enemy damage (candidate), Reduce physical defence (candidate) |
| **Specialisation/talent** | Slow, Fear / forced fleeing |
| **Undecided** | — |
| **Not proposed** | Root, Incapacitate / disorient, Silence / spell lockout, Increase magical vulnerability, Reduce healing received, Drain / disrupt resources |

### Healing, defence and group support

| Placement | Capabilities |
|---|---|
| **Core class** | Offensive group support, Control resistance / removal |
| **Specialisation/talent** | Self-healing, Absorption / magical barriers, Protect / intercept for allies, Defensive group support, Threat reduction / redirection |
| **Undecided** | — |
| **Not proposed** | Direct ally healing, Group healing, Healing over time, Cleanse harmful effects, Remove enemy buffs, Restore ally resources, Resurrection |

### Offensive and tactical mechanics

| Placement | Capabilities |
|---|---|
| **Core class** | Periodic bleeding damage (Maim), Area damage (Cleave), Charge / dash / leap (candidate) |
| **Specialisation/talent** | Execute / finishing attacks, Bleeding-focused combat beyond the core Maim bleed |
| **Undecided** | — |
| **Not proposed** | Stealth / concealment, Detect / track hidden targets, Traps, Persistent ground effects, Combat companions / summons, Transformation / shapeshifting, Poison-based combat |

### Equipment and fighting styles

| Placement | Capabilities |
|---|---|
| **Core class** | Two-handed melee weapons, Shields |
| **Specialisation/talent** | Dual wield, Bows / crossbows, Unarmed combat |
| **Undecided** | — |
| **Not proposed** | — |

Shared basics such as direct offense, target selection and enough personal survival to solo level are requirements even when the table does not enumerate them. A spec intended to tank or heal must receive a complete working package for that role; no other class's presence is presumed.

## 8. Magical schools and equipment — assign after mechanics

**Schools:** **Physical** by default. Magical schools must not be silently assigned to ordinary maneuvers to make the class more interesting.

**Equipment direction:** Broad martial weapon proficiency; two-handed and shield fighting are clear directions. Dual wielding is a candidate spec/talent distinction. Decide whether Guardian strictly requires a shield.

School selection follows the full mechanical toolkit, then names, icons, animations, VFX and audio are authored **last**. Do not manufacture a Fire spell to fill a Fire slot, or assign a status effect merely from a damage school. Physical damage is not among the eight magic schools.

## 9. Group play, solo play and capability overlap

Guardian should reliably tank without being the only tank; Exemplar offers interrupts, control and tactical support. Encounters cannot presume an Exemplar-only disarm, rally or threat reset.

Design tests must confirm the class can survive and complete reasonable solo content, and that group encounters can be addressed by **multiple distinct class compositions**. Its unique strengths should be attractive, not required. Equivalent capabilities may differ in cooldown, range, reliability and cost.

## 10. Further consideration required

1. Confirm runtime execution of the approved basic-auto-attack-only Momentum generation and 3-point cap; no second maneuver currency.
2. Define Momentum decay and recovery after defensive failure; preserve the agreed weapon-speed-based generation and expenditure tiers.
3. Establish which **additional** strong control options are core or exclusive to Battlemaster; Pommel Strike's 3-second stun is already core.
4. Determine if Slayer is dual-wield-only or more flexible.
5. Determine exact shield and weapon restrictions for Guardian.
6. Balance class mobility against Agent and Wayfarer.
7. Design tactical support without creating mandatory group attack bonuses.
8. Specify Precise Strike's replacement level, cost and effect; Swift Strike is already designated for replacement.

## 11. Criteria for continuing ability-list authoring

- At low levels the Exemplar already makes tactical choices around attacks and responses.
- Guardian can hold threat and survive with reasonable encounter positioning.
- Battlemaster, Guardian and Slayer share understandable Momentum but produce different tactical rhythms.

Also confirm there is no essential role gap at each level band, no requirement that a party invite Exemplar to overcome ordinary boss mechanics, no accidental duplication with adjacent classes, and no school/icon/animation decision driving the original mechanics. Continue the named spell/talent roster beyond level 10 without revising the approved early progression implicitly. Unspecified level requirements, cooldowns, ranges, replacement behaviour and numerical balance require a subsequent explicit authoring decision before runtime asset implementation.
