# Ninth Age — Wildspeaker Class Design PDD

**Status:** Draft / Preliminary Toolkit Design — **not an implementation specification**  
**Project:** Ninth Age  
**Last updated:** 2026-12-10  
**Scope:** Wildspeaker class fantasy, baseline combat loop, provisional capabilities, progression, specialisations and outstanding authoring decisions

### Shared stat and equipment contract

Use the [Character Stats and Progression PDD](../Character-Stats-and-Progression-PDD.md), [Combat System PDD](../Combat-System-PDD.md) and [Items, Equipment and Loot PDD](../Items-Equipment-and-Loot-PDD.md) for the direct Attack/Power, Defence, Resistance and Recovery catalogue and the Common/Uncommon/Rare equipment allowances. Class identity is expressed through authored base ability magnitudes, resource progression, talents, opportunity frequency and conversion efficiency rather than separate itemised hit/crit/haste ratings or passive avoidance. If this class uses Mana, ordinary substantive spells target 8–10% intrinsic Mana and the reference level-70 Mana split is 60% intrinsic/40% equipment. Intrinsic Recovery is class-authored by combat state; Injury Recovery has no intrinsic source. Active Dodge/Parry/Block use guaranteed eligible opportunities, not passive avoidance chances. Crit-specialised builds should not normally attain ~20% crit against contemporary targets until acquiring level-70 gear; exact conversion factors and rotation sustainability remain tuning. Existing class-specific mechanics and Cast Pressure rules remain distinct.

---

## 1. Authority and design status

This document is subordinate to the [Class Design PDD](../Class-Design-PDD.md) and must be read alongside the [Abilities and Talents PDD](../Abilities-and-Talents-PDD.md), [Combat System PDD](../Combat-System-PDD.md) and [Dungeon and Group Content PDD](../Dungeon-and-Group-Content-PDD.md).

**Established project direction:** Eight-class roster, class-first ability design, shared early baseline, progressively deeper gameplay, level-10 active specialisation with all three talent trees open, mid-to-late emphasis for major specialisation spells, ability replacement when useful, and avoiding class-mandatory group composition.

**Provisional in this document:** Proposed individual ability functions, resource loops, specialisation roles, school/weapon access, and every `C/T/?/—` allocation below. These are design candidates to validate, **not** automatically granted abilities, final equipment constraints or numerical balance. Do not implement or name individual abilities solely from this draft.

## 2. Identity and differentiation

A channel for growth, decay, weather and natural balance. Wildspeakers engage with nature as interconnected systems rather than simply casting spells that happen to be green or blue.

**Design boundary:** Wayfarer uses knowledge, skill and traps; Wildspeaker works with primal energies, inscribed constructs, restorative cycles and transformations. The Wildspeaker should not be a conventional Shaman or Druid copy.

### Cast Pressure and combat proficiency (agreed 2026-12-05)

The provisional Cast Pressure consequence follows the former Naturalist design: reduced healing and damage output on resolution, affecting raw healing before Injury removal. No cast-duration extension. A distinct Wildspeaker consequence remains open.

Use the shared [Combat System PDD](../Combat-System-PDD.md): eligible incoming attacks add one percentage point per second of their own unmodified base swing/cast duration, not their damage magnitude; add contributions within the active cast and reset on completion, cancellation or interruption. Conversion and caps are tuneable. No equipment Haste or Pressure Resistance rating. Class/talent effects may modify surplus Attack-to-critical conversion and Pressure consequences; player criticals generate Injury subject to target-wide diminishing returns and NPC caps.

## 3. Class mechanic and expected combat loop

**Totem construction and rune inscription** is the approved direction, superseding Attunement as the primary design concept. Growth, Decay and Storm remain thematic domains, not a second mandatory resource system.

The Wildspeaker establishes an initially uninscribed natural construct; ordinary abilities may apply authored runes; the construct then expresses or awakens their effects. Example inscriptions: Growth (restoration), Decay (periodic damage), Storm (lightning), Stone (protection), Roots (movement restriction). Effects, activation and duration are candidates, not a final rune catalogue.

Use a limited, readable construct state. One active totem and approximately three inscription slots are candidate defaults, not locked values. No arbitrary runtime combination effects, separate predefined totem per effect, mandatory crafting materials, or numerous rune-specific buttons. Ordinary abilities work without a totem. Explore relocation or re-establishment for mobile encounters.

## 4. Base-class ability toolkit — mechanical responsibilities

Shared candidates: natural damage, restoration or survival, weather magic, a means to establish a construct, ordinary spells that inscribe it, and an activation or relocation interaction if necessary. Keep the early bar within the existing budget; do not introduce separate buttons for every rune. The construct should contribute differently by specialisation without requiring three independent systems.

## 5. Progression and talent development

Early levels teach natural magic and the simplest construction/inscription interaction. At level 10 choose Warden, Totemist or Primalist and receive an identity-defining ability. All three talent trees remain open. Later talents deepen defensive, restorative or offensive use of the shared construct, with advanced transformations and weather where appropriate.

## 6. Specialisations

| Specialisation | Intended role | Theme and mechanical direction |
|---|---|---|
| Warden | Tank | Natural resilience, defensive inscriptions, protection and potential defensive transformation. Must have reliable threat and mobile-encounter defence. |
| Totemist | Healer | Restoration, group healing, advanced construct inscription and activation. |
| Primalist | DPS | Offensive natural magic, storms, destructive inscriptions and physical transformation. Exact melee/ranged mix remains open. |

## 7. Provisional capability allocation

**Coverage status:** Candidate capability planning, not an approved ability catalogue. Knockback abilities are excluded across the roster. See the parent PDD for role coverage and the remaining cross-class capability audit.

The following is the Wildspeaker column of the cross-class [capability matrix](../Class-Design-PDD.md#21-preliminary-cross-class-capability-matrix-2026-10-14), transposed here to support ability authoring. **Core** means a candidate base-class capability; **specialisation/talent** means access through at least one possible spec or talent (not all specs); **open** requires a decision; **not proposed** is not a permanent ban.

### Crowd control and debuffs

| Placement | Capabilities |
|---|---|
| **Core class** | Root, Slow |
| **Specialisation/talent** | Interrupt casting, Taunt, Reduce enemy damage, Increase magical vulnerability |
| **Undecided** | — |
| **Not proposed** | Stun, Incapacitate / disorient, Fear / forced fleeing, Silence / spell lockout, Disarm, Reduce physical defence, Reduce healing received, Drain / disrupt resources |

### Healing, defence and group support

| Placement | Capabilities |
|---|---|
| **Core class** | Self-healing, Direct ally healing, Healing over time, Cleanse harmful effects, Defensive group support |
| **Specialisation/talent** | Group healing, Absorption / magical barriers, Protect / intercept for allies, Remove enemy buffs, Restore ally resources, Offensive group support, Resurrection, Control resistance / removal |
| **Undecided** | — |
| **Not proposed** | Threat reduction / redirection |

### Offensive and tactical mechanics

| Placement | Capabilities |
|---|---|
| **Core class** | Periodic damage, Area damage, Persistent ground effects |
| **Specialisation/talent** | Charge / dash / leap, Detect / track hidden targets, Combat companions / summons, Transformation / shapeshifting, Poison-based combat |
| **Undecided** | — |
| **Not proposed** | Execute / finishing attacks, Stealth / concealment, Traps, Bleeding-focused combat |

### Equipment and fighting styles

| Placement | Capabilities |
|---|---|
| **Core class** | — |
| **Specialisation/talent** | Two-handed melee weapons, Shields, Unarmed combat |
| **Undecided** | — |
| **Not proposed** | Dual wield, Bows / crossbows |

Shared basics such as direct offense, target selection and enough personal survival to solo level are requirements even when the table does not enumerate them. A spec intended to tank or heal must receive a complete working package for that role; no other class's presence is presumed.

## 8. Magical schools and equipment — assign after mechanics

**Schools:** Likely **Earth, Air and Water**. **Fire is not required or presumed**. Other school access is not automatic; the natural cycle and mechanics determine final schools. Physical transformation attacks remain Physical when appropriate.

**Equipment direction:** Hybrid equipment support is open. Warden shield/armour, Primalist two-handed weapons and actual forms must be decided rather than inferred.

School selection follows the full mechanical toolkit, then names, icons, animations, VFX and audio are authored **last**. Do not manufacture a Fire spell to fill a Fire slot, or assign a status effect merely from a damage school. Physical damage is not among the eight magic schools.

## 9. Group play, solo play and capability overlap

Warden is a tank candidate; Totemist a healer candidate; both should be competitive alongside other role providers. Environmental advantages and totems must be useful but not irreplaceable.

Design tests must confirm the class can survive and complete reasonable solo content, and that group encounters can be addressed by **multiple distinct class compositions**. Its unique strengths should be attractive, not required. Equivalent capabilities may differ in cooldown, range, reliability and cost.

## 10. Further consideration required

- Define construct lifetime, placement, ownership, targeting, activation, relocation, destruction and limits; establish independently authored rune effects and duplicate/overwrite rules.
- Define how each ordinary spell inscribes a totem and whether awakening is automatic or explicit; decide whether any Attunement remnant adds genuine value (not a mandatory second system).
- Establish Warden threat and mitigation, Totemist sustainable healing and Primalist's weather/transformation damage loop.
- Preserve weather magic, natural cycles, and cultural distinctions; no general ancestry-related ability is assumed for all races.
- Validate equipment, schools, encounter mobility and PvP visibility, active-construct caps and replication. Cast Pressure output reduction remains provisional.

## 11. Criteria before ability-list authoring

All three specs share the constructed-totem loop with accessible ordinary spells. Warden tanks, Totemist heals, Primalist deals damage; moving encounters must not disable the mechanic. Verify role completeness, solo viability, readable construct state and no mandatory encounter utility. Rune effects and numerical parameters are not implementation-ready.
