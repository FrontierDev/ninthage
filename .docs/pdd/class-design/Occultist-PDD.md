# Ninth Age — Occultist Class Design PDD

**Status:** Draft / Preliminary Toolkit Design — **not an implementation specification**  
**Project:** Ninth Age  
**Last updated:** 2026-12-10  
**Scope:** Occultist class fantasy, baseline combat loop, provisional capabilities, progression, specialisations and outstanding authoring decisions

### Shared stat and equipment contract

Use the [Character Stats and Progression PDD](../Character-Stats-and-Progression-PDD.md), [Combat System PDD](../Combat-System-PDD.md) and [Items, Equipment and Loot PDD](../Items-Equipment-and-Loot-PDD.md) for the direct Attack/Power, Defence, Resistance and Recovery catalogue and the Common/Uncommon/Rare equipment allowances. Class identity is expressed through authored base ability magnitudes, resource progression, talents, opportunity frequency and conversion efficiency rather than separate itemised hit/crit/haste ratings or passive avoidance. If this class uses Mana, ordinary substantive spells target 8–10% intrinsic Mana and the reference level-70 Mana split is 60% intrinsic/40% equipment. Intrinsic Recovery is class-authored by combat state; Injury Recovery has no intrinsic source. Active Dodge/Parry/Block use guaranteed eligible opportunities, not passive avoidance chances. Crit-specialised builds should not normally attain ~20% crit against contemporary targets until acquiring level-70 gear; exact conversion factors and rotation sustainability remain tuning. Existing class-specific mechanics and Cast Pressure rules remain distinct.

---

## 1. Authority and design status

This document is subordinate to the [Class Design PDD](../Class-Design-PDD.md) and must be read alongside the [Abilities and Talents PDD](../Abilities-and-Talents-PDD.md), [Combat System PDD](../Combat-System-PDD.md) and [Dungeon and Group Content PDD](../Dungeon-and-Group-Content-PDD.md).

**Established project direction:** Eight-class roster, class-first ability design, shared early baseline, progressively deeper gameplay, level-10 active specialisation with all three talent trees open, mid-to-late emphasis for major specialisation spells, ability replacement when useful, and avoiding class-mandatory group composition.

**Provisional in this document:** Proposed individual ability functions, resource loops, specialisation roles, school/weapon access, and every `C/T/?/—` allocation below. These are design candidates to validate, **not** automatically granted abilities, final equipment constraints or numerical balance. Do not implement or name individual abilities solely from this draft.

## 2. Identity and differentiation

A practitioner of esoteric magic who manipulates power through curses, voluntary pacts and coercive binding of lesser entities. Forbidden status varies by culture.

**Design boundary:** Sorcerers manipulate primordial magic directly; Occultists manipulate curses or acquire external power under conditions. Mystics manipulate spirit and consciousness directly; Votaries manifest Light through conviction.

### Cast Pressure and combat proficiency (agreed 2026-12-05)

Accumulated Cast Pressure increases resource cost on cast resolution; failure to meet the final cost prevents normal resolution. Pressure does not extend the cast. Exact cost/refund and channel timing are unresolved.

Use the shared [Combat System PDD](../Combat-System-PDD.md): eligible incoming attacks add one percentage point per second of their own unmodified base swing/cast duration, not their damage magnitude; add contributions within the active cast and reset on completion, cancellation or interruption. Conversion and caps are tuneable. No equipment Haste or Pressure Resistance rating. Class/talent effects may modify surplus Attack-to-critical conversion and Pressure consequences; player criticals generate Injury subject to target-wide diminishing returns and NPC caps.

## 3. Class mechanic and expected combat loop

The class harnesses occult power through esoteric knowledge, voluntary bargains or involuntary extraction. Pacts are the defining Pactbound mechanic, not a compulsory class-wide system.

**Essence is a candidate, not an approved resource.** A shared loop may acquire and spend Essence via afflictions (Hexwright), fulfilled obligations (Pactbound), or extracted power (Binder). First establish a common early toolkit and ensure these acquisition methods do not become three disconnected resources.

Candidate loop: apply a hex or other shared occult effect, acquire power through the relevant discipline, spend it on an authored effect, and manage its cost or limitation. No assumption of permanently available pets or patrons granting power to habitual oathbreakers.

## 4. Base-class ability toolkit — mechanical responsibilities

Shared candidates: reliable occult damage; an affliction or curse; a defensive response; interruption/control; a resource acquisition or expenditure interaction; situational utility. All must work for Hexwright without needing a patron, and for Pactbound and Binder without conflating consensual agreements with coercion. Exact named spells and resource model are open. Author only the smallest coherent shared kit within the existing level-10 budget.

## 5. Progression and talent development

Introduce the common occult loop before level 10. At level 10 choose Hexwright, Pactbound or Binder and automatically receive an identity-defining ability. All three talent trees remain available for investment. Later talents deepen the chosen method of acquisition and modify shared spells; do not make patron obligations or permanent summons compulsory for the other specialisations.

## 6. Specialisations

| Specialisation | Intended role | Theme and mechanical direction |
|---|---|---|
| Hexwright | Caster DPS/control | Curses, sustained afflictions, debilitating effects, curse interactions and ritual knowledge; no required patron. |
| Pactbound | Caster DPS/support | Voluntary negotiated agreement with a more powerful entity; fulfil obligations, invoke borrowed power and accept associated costs. |
| Binder | Caster DPS/control | Forcibly bind lesser entities in vessels or seals, extract their supernatural essence and manifest selected capabilities. Not a conventional permanent-pet spec. |

Oathbreaker is removed from the roster. Pactbound honours agreements; Binder's coercive extraction is a distinct relationship, not patron betrayal. Exact resource and summon behaviour are open.

## 7. Provisional capability allocation

**Coverage status:** Candidate capability planning, not an approved ability catalogue. Knockback abilities are excluded across the roster. See the parent PDD for role coverage and the remaining cross-class capability audit.

The following is the Occultist column of the cross-class [capability matrix](../Class-Design-PDD.md#21-preliminary-cross-class-capability-matrix-2026-10-14), transposed here to support ability authoring. **Core** means a candidate base-class capability; **specialisation/talent** means access through at least one possible spec or talent (not all specs); **open** requires a decision; **not proposed** is not a permanent ban.

### Crowd control and debuffs

| Placement | Capabilities |
|---|---|
| **Core class** | Fear / forced fleeing, Silence / spell lockout, Reduce enemy damage, Increase magical vulnerability, Reduce healing received, Drain / disrupt resources |
| **Specialisation/talent** | Root, Incapacitate / disorient, Interrupt casting |
| **Undecided** | — |
| **Not proposed** | Stun, Slow, Disarm, Taunt, Reduce physical defence |

### Healing, defence and group support

| Placement | Capabilities |
|---|---|
| **Core class** | Remove enemy buffs |
| **Specialisation/talent** | Self-healing, Absorption / magical barriers, Protect / intercept for allies, Cleanse harmful effects, Restore ally resources, Threat reduction / redirection |
| **Undecided** | — |
| **Not proposed** | Direct ally healing, Group healing, Healing over time, Offensive group support, Defensive group support, Resurrection, Control resistance / removal |

### Offensive and tactical mechanics

| Placement | Capabilities |
|---|---|
| **Core class** | Periodic damage |
| **Specialisation/talent** | Area damage, Execute / finishing attacks, Persistent ground effects, Combat companions / summons, Poison-based combat |
| **Undecided** | — |
| **Not proposed** | Charge / dash / leap, Stealth / concealment, Detect / track hidden targets, Traps, Transformation / shapeshifting, Bleeding-focused combat |

### Equipment and fighting styles

| Placement | Capabilities |
|---|---|
| **Core class** | — |
| **Specialisation/talent** | — |
| **Undecided** | — |
| **Not proposed** | Dual wield, Two-handed melee weapons, Shields, Bows / crossbows, Unarmed combat |

Shared basics such as direct offense, target selection and enough personal survival to solo level are requirements even when the table does not enumerate them. A spec intended to tank or heal must receive a complete working package for that role; no other class's presence is presumed.

## 8. Magical schools and equipment — assign after mechanics

**Schools:** **Shadow** and **Chaos** are plausible schools; other schools may be available through a pact but are not implied by the existence of outside patrons. Choose school only after deciding the individual spell function. Shadow magic's social reception belongs to lore, not automatic alignment.

**Equipment direction:** Likely light armour and magical implements; no ordinary martial weapon identity has been established.

School selection follows the full mechanical toolkit, then names, icons, animations, VFX and audio are authored **last**. Do not manufacture a Fire spell to fill a Fire slot, or assign a status effect merely from a damage school. Physical damage is not among the eight magic schools.

## 9. Group play, solo play and capability overlap

Provides debilitation, spell interference and conditional utility; summons may support encounters but must not create encounter mechanics only an Occultist pet can solve.

Design tests must confirm the class can survive and complete reasonable solo content, and that group encounters can be addressed by **multiple distinct class compositions**. Its unique strengths should be attractive, not required. Equivalent capabilities may differ in cooldown, range, reliability and cost.

## 10. Further consideration required

- Establish a shared class mechanic and author a coherent base toolkit; test Essence as a candidate.
- Define Hexwright curse stacking, interaction and boss viability; Pactbound patron/obligation scope and costs; Binder vessel, extraction, entity eligibility and manifestation limits.
- Decide resource, equipment, school access and Cast Pressure tuning without changing the existing increased-resolution-cost direction.
- Ensure no mandatory class slot or excessive summon/network burden.

## 11. Criteria before ability-list authoring

All three specs share meaningful ordinary abilities and have distinct, readable power-acquisition loops. Hexwright functions without a patron; Pactbound agreements are honoured; Binder extracts from lesser entities. Verify solo and group DPS, control immunity counterplay, role completeness and ordinary encounter composition flexibility. Numerical costs, spells and talents remain open.
