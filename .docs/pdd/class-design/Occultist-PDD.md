# Ninth Age — Occultist Class Design PDD

**Status:** Active design baseline — agreed shared mechanics and level 1–10 toolkit; specialisation milestones and tuning at mixed confidence — **not an implementation specification**  
**Project:** Ninth Age  
**Last updated:** 2026-12-16  
**Scope:** Occultist class fantasy, baseline combat loop, provisional capabilities, progression, specialisations and outstanding authoring decisions

### Shared stat and equipment contract

Use the [Character Stats and Progression PDD](../Character-Stats-and-Progression-PDD.md), [Combat System PDD](../Combat-System-PDD.md) and [Items, Equipment and Loot PDD](../Items-Equipment-and-Loot-PDD.md) for the direct Attack/Power, Defence, Resistance and Recovery catalogue and the Common/Uncommon/Rare equipment allowances. Class identity is expressed through authored base ability magnitudes, resource progression, talents, opportunity frequency and conversion efficiency rather than separate itemised hit/crit/haste ratings or passive avoidance. If this class uses Mana, ordinary substantive spells target 8–10% intrinsic Mana and the reference level-70 Mana split is 60% intrinsic/40% equipment. Intrinsic Recovery is class-authored by combat state; Injury Recovery has no intrinsic source. Active Dodge/Parry/Block use guaranteed eligible opportunities, not passive avoidance chances. Crit-specialised builds should not normally attain ~20% crit against contemporary targets until acquiring level-70 gear; exact conversion factors and rotation sustainability remain tuning. Existing class-specific mechanics and Cast Pressure rules remain distinct.

---

## 1. Authority and design status

This document is subordinate to the [Class Design PDD](../Class-Design-PDD.md) and must be read alongside the [Abilities and Talents PDD](../Abilities-and-Talents-PDD.md), [Combat System PDD](../Combat-System-PDD.md) and [Dungeon and Group Content PDD](../Dungeon-and-Group-Content-PDD.md).

**Established project direction:** Eight-class roster, class-first ability design, shared early baseline, progressively deeper gameplay, level-10 active specialisation with all three talent trees open, mid-to-late emphasis for major specialisation spells, ability replacement when useful, and avoiding class-mandatory group composition.

**Established Occultist direction (2026-12-15–16):** class-wide channelled pacts with randomly selected spell obligations; Pactbound-exclusive fulfilment rewards; one persistent lesser-entity binding for all Occultists, with indefinite manifestation exclusive to active Binder; the early shared spellbook; the one-curse baseline and talent-gated second curse; Malediction, Hexstorm, Grand Hex and Plague of Shadows interactions; and Possession as the Pactbound culmination. This document records the newer Occultist-specific decisions where the parent PDD still describes the earlier pact and pet model.

**Provisional:** exact tuning, pact catalogue and effects, entity capabilities, spell schools, equipment access, later trainer levels, talent depths and the proposed milestone mechanics identified below. The capability matrix remains a candidate allocation. No runtime implementation or numerical balance approval is implied.

## 2. Identity and differentiation

A practitioner of esoteric magic who manipulates power through curses, voluntary pacts and coercive binding of lesser entities. Forbidden status varies by culture. The Occultist is defined by periodic and conditional damage rather than a single magical school: establish harmful conditions, then exploit them. Direct damage supplies reliable baseline offence without making the class a second Sorcerer.

**Design boundary:** Sorcerers manipulate primordial magic directly; Occultists manipulate curses or acquire external power under conditions. Mystics manipulate spirit and consciousness directly; Votaries manifest Light through conviction.

### Cast Pressure and combat proficiency (agreed 2026-12-05)

Accumulated Cast Pressure increases resource cost on cast resolution; failure to meet the final cost prevents normal resolution. Pressure does not extend the cast. Exact cost/refund and channel timing are unresolved.

Use the shared [Combat System PDD](../Combat-System-PDD.md): eligible incoming attacks add one percentage point per second of their own unmodified base swing/cast duration, not their damage magnitude; add contributions within the active cast and reset on completion, cancellation or interruption. Conversion and caps are tuneable. No equipment Haste or Pressure Resistance rating. Class/talent effects may modify surplus Attack-to-critical conversion and Pressure consequences; player criticals generate Injury subject to target-wide diminishing returns and NPC caps.

## 3. Class mechanics and expected combat loop

All three specialisations share afflictions, curses, pacts and lesser-entity binding. Their mastery differs: Hexwright manipulates damaging effects, Pactbound cultivates contractual power, and Binder manipulates the bound entity. A pact is not a binding, and the greater entity is not the permanent pet.

### 3.1 Afflictions and curses

- **Affliction is not a curse.** It is a periodic damaging aura and does not consume a curse slot.
- An Occultist may maintain at most **one curse per target**, increased to **two** through a Hexwright talent. Selecting Hexwright alone does not grant a second slot; there is no third slot.
- Curses may be damaging or debilitating; damaging curses may depend on actions or other conditions rather than time alone. Curse of Reprisal is the early conditional damage spell.
- The limit is intended to be per casting Occultist, per target, including curses spread through Plague of Shadows. Replacement of an existing curse when the limit is exceeded requires explicit authoring; replacing the oldest is a candidate, not a locked rule.
- Trigger restrictions, internal cooldowns and PvP counterplay must be specified for conditional damage. The baseline loop must remain viable against stationary enemies, control-immune bosses and targets that do not spend Mana.
- Keep separate authored aura identities and reusable aura effects under the Combat System PDD. A curse classification or damage school does not by itself define periodic damage, triggered damage, or a trigger event.

### 3.2 Pacts — class-wide combat mechanic (agreed)

Pacts are voluntary agreements with greater supernatural entities. Every Occultist specialisation may enter a pact. A pact is a commitment for a duration, not merely a toggled stance.

| Property | Design |
|---|---|
| Negotiation | A **channelled spell**; longer actual channel time results in longer binding duration. |
| Boon | An authored benefit granted while bound. Longer channels extend duration, not necessarily potency. |
| Obligation pool | Each pact has its own predefined set of eligible spells. |
| Active obligations | A list of required spell casts randomly selected from that pact's pool each time a new pact is established. |
| Fulfilment | Cast the required spells during the binding period; the working model is a fully visible, unordered list. |
| Success | Fulfilling all obligations prevents punishment. It does not end the pact or grant any additional reward except through Pactbound. |
| Expiration and breach | Remove the pact boon at expiration and evaluate outstanding obligations. Failure incurs punishment; pact-specific punishments and scaling with unfulfilled obligations are candidates. |

**Working defaults, not locked tuning:** one active pact at a time, a stationary channel, partial channel duration yielding a shorter pact, no free cancellation or replacement during the binding, no ordinary dispel, and out-of-combat negotiation permitted. A candidate mapping is 1–5 completed channel seconds to 12–60 seconds of binding and 1–5 required spell casts respectively. Neither those numbers nor proportional obligation count are approved balance. Interruption versus voluntary release, channel cost/Pressure, minimum commitment, duplicate obligations, repeat casts, valid targets, whether casts must resolve successfully, eligibility of learned spells/ranks and expiry/death/log-out handling need explicit decisions. Avoid impossible obligations or obligations that compel disruptive group play.

Each authored pact should specify its boon, obligation pool, breach punishment, and Pactbound-specific Favour, Entreaty and Possession spell package. Binder-specific entity augmentation and Hexwright-specific curse augmentation are proposed talent directions, not rewards for fulfilment.

**First pact:** Pact of Ruin at level 6. Its proposed boon enhances damaging afflictions. A pool can draw from already learned eligible spells (e.g. Eldritch Flare, Affliction, Curse of Reprisal and Blood Offering); actual selection rules and boon are not final. Later pacts must be individually authored; Blood, Torment, Inferno, Hunger and Entropy remain examples, not an approved catalogue.

### 3.3 Lesser-entity binding — class-wide world activity (agreed)

Binding is coercive subjugation of a lesser entity, independent of consensual pacts with greater entities.

- All Occultists learn **Bind Entity at level 10** and can maintain **exactly one binding at most**.
- To acquire or change a binding, locate an eligible entity of the desired type in the world and perform the binding ritual. Binding a new entity replaces the previous binding. There is no collection or roster of previously bound entities to recall.
- The binding is persistent character state. Death of a manifestation is not loss of the underlying binding; persistence through logout is the intended model.
- **Only the active Binder specialisation can manifest the bound entity indefinitely as a controllable combat pet.** Other Occultists can still bind an entity and use its power, but do not receive permanent manifestation.
- Passive benefits, extractable entity abilities and temporary manifestation for non-Binders remain candidates; their exact availability and contribution to the spell budget are unresolved.
- Entity type, rather than rarity alone, should determine meaningful capabilities. Cosmetic variants rather than strictly superior rare pets are a proposed approach. Eligible creature taxonomy, acquisition conditions, pet controls, defeat/re-manifestation and specialisation-switch cleanup need authoring.

This establishes a class-specific world activity: seek a suitable entity and commit to the binding rather than collect every entity. Binding choice is long-term, whereas a pact is a temporary combat commitment.

### 3.4 Resources and ordinary combat

Mana is the proposed conventional resource; Blood Offering converts Health into Mana. Pacts and bindings already provide meaningful class-specific state. **Essence is not an approved resource** and is not required by this baseline; do not introduce a second numerical resource simply to unify the specialisations.

Ordinary combat: establish Affliction and a suitable curse, use direct damage when appropriate, manage Health/Mana, negotiate and satisfy a pact when useful, and exploit the chosen specialisation's mechanics. No compulsory patron is required for ordinary baseline spells to function. A pact is available to all specialisations, not mandatory for every pull.

## 4. Level 1–10 shared class toolkit

All eight entries are shared trainer-learned class spells, independent of active specialisation. Levels and names below record the current discussion baseline; unapproved tuning is marked as such.

| Level | Spell | Theme | Mechanical design / known parameters |
|---|---|---|---|
| **1** | **Eldritch Flare** | General offence | Short-cast single-target direct damage. Later superseded by Eldritch Wrath. Proposed 1.5-sec cast, no cooldown. |
| **1** | **Affliction** | Hexwright | Baseline periodic damage; **not a curse**. Proposed 18-sec duration; tick schedule, school and coefficients open. Eligible for Malediction, Hexstorm and Plague of Shadows. |
| **2** | **Curse of Reprisal** | Hexwright | Conditional damage when the afflicted enemy performs an eligible offensive action. Trigger eligibility and cadence open. The only early curse in this toolkit. |
| **4** | **Blood Offering** | General resource management | Sacrifices Health to restore Mana. Conversion, minimum Health and cast/cooldown rules open. |
| **6** | **Pact of Ruin** | Pactbound | Channel to enter a pact; actual channel duration determines binding duration. Generates randomly selected spell obligations from its authored pool. Boon and punishment open. |
| **6** | **Esoteric Ward** | General utility | Long-duration self-buff increasing magical Resistances, independent of pact or binding. Name, 30-min duration and bonus are working proposals. |
| **8** | **Dread** | General control | Causes the target to flee in fear. Duration, cooldown and control rules open. |
| **10** | **Bind Entity** | Binder | Locates and binds one eligible lesser entity through a ritual; replaces any previous binding. Does not grant a permanent pet by itself. |

**Level-10 budget:** six shared combat abilities and two shared utilities (Esoteric Ward and Bind Entity), plus one automatically granted active-specialisation ability = seven combat abilities and two utilities before talent investment. This assumes the two utilities are classified as such and does not count unapproved entity-granted abilities. Reconcile any further learnable passive or active ability with the shared budget; ranks are not new abilities.

### 4.1 Later shared class progression

| Spell | Intended progression and function |
|---|---|
| **Eldritch Wrath** | Later, longer-cast replacement for Eldritch Flare. Proposed 2.5-sec cast, higher damage per second and Mana efficiency, no cooldown. Flare may remain situationally useful where shorter casts matter. Exact unlock, school and coefficients open. Neither requires a pact or bound entity. |
| **Plague of Shadows** | Shared propagation spell (formerly working name Propagation). Spreads the caster's Affliction, curses and **Grand Hex** from the selected enemy to nearby enemies. Proposed level 20 class-trainer unlock, analogous to Hailstorm in the Sorcerer PDD. |

**Plague of Shadows contract:** source effects remain intact and the working model copies their remaining duration to recipients rather than refreshing them to full duration. Respect the per-caster curse limit on every recipient. Grand Hex must be propagatable even though it does not occupy a curse slot; the shared spell does not grant Grand Hex to non-Hexwrights. Scope is explicitly the caster's eligible authored effects, not arbitrary debuffs or other players' auras. Radius, target cap, cooldown, copy-versus-refresh on existing effects, replacement policy, periodic phase and proc/snapshot treatment remain unresolved. Propagation is not intended to deal an additional automatic damage instance merely by copying an aura.

Further conditional curses, dispel, resource disruption, silence, vulnerability and anti-healing remain potential later shared or talent abilities under the capability matrix. Do not add multiple early curses or manufacture spells to cover every damage school.

## 5. Progression and talent development

Follow the [Sorcerer PDD](Sorcerer-PDD.md) milestone model: **introduction → advanced mastery → rotation-transforming culmination**. These are conceptual milestones, not mandated ten-level intervals. At level 10 the active specialisation automatically grants its defining introductory ability, without talent expenditure. Later spells are talent-granted; all three talent trees remain open for investment subject to ordinary prerequisites and explicitly authored dependencies. Spell ranks continue through level 70. Capstones must alter gameplay rather than merely increase damage; role viability must precede them.

| Specialisation | Intended role | Level-10 introduction | Advanced mastery | Culmination |
|---|---|---|---|---|
| **Hexwright** | Ranged DPS/control | Malediction | Hexstorm | Grand Hex |
| **Binder** | Ranged DPS/control | Manifest Entity | Extract Essence (proposed) | Greater Invocation (proposed) |
| **Pactbound** | Ranged DPS (support effects possible) | Invoke Favour | Entreaty (working name) | Possession |

Oathbreaker is removed. Do not reintroduce it as a pact specialisation. Milestone acquisition depth, coefficients and the provisional details below are open; the active-Binder restriction on indefinite manifestation is not bypassed by off-spec talent investment.

## 6. Specialisation mechanics

### 6.1 Hexwright — mastery of curses and afflictions

Hexwright uses shared pact power to augment damaging auras, but receives no reward simply for completing obligations. Talent directions include curse augmentation, propagation, periodic frequency, duration and controlled activation. The talent allowing two simultaneous curses is a separate passive, not part of the level-10 ability. No automatic cross-trigger talent or Interweave milestone is approved.

| Spell | Acquisition | Mechanical design |
|---|---|---|
| **Malediction** | Level 10 active Hexwright | Immediately triggers one additional damaging effect from the caster's Affliction and each of their damaging curses on the target, bypassing ordinary trigger conditions for those additional damage instances. Does not consume duration or reset the ordinary periodic schedule. Proposed instant, 12-sec cooldown. |
| **Hexstorm** | Advanced talent | Channelled AoE; each tick deals its own damage to each enemy affected by the caster's Affliction or curses, with a damage contribution for each eligible debuff on that enemy. Unaffected enemies take no damage. Does not consume or individually trigger those auras. Ground targeting, stationary 5-sec channel, 1-sec ticks and no cooldown are proposed. |
| **Grand Hex** | Culmination talent | Applies a temporary hex causing the caster's offensive spell casts against the affected enemy to trigger existing Affliction and damaging curses. Grand Hex can be spread via Plague of Shadows. Working design: no independent damage and no curse slot consumption. |

**Hexstorm contract:** with the current aura catalogue, a target with Affliction contributes one damage unit; Affliction plus one curse contributes two; Affliction plus two curses contributes three. Non-damaging curses are intended candidate contributors because Hexstorm deals its own damage. Grand Hex is not automatically an extra damage-counting curse; whether other future afflictions count requires explicit eligibility. Damage/tick, area, duration and target budget are tuning. Future ticks stop on channel interruption or cancellation under the ordinary channel rules.

**Grand Hex contract:** the offensive-spell trigger is the rotation-transforming feature. Define eligible casts, target scope, internal cooldown and proc provenance so triggered damage cannot recursively retrigger Grand Hex or other forced activations. The suggested interaction in which Hexstorm ticks trigger Grand Hex is **provisional**, not approved: distinguish an actual spell cast from a channel tick and decide the per-target cadence before implementation. Propagating Grand Hex is agreed regardless of that decision.

**Illustrative advanced AoE loop:** apply Affliction and up to two curses (with the talent), apply Grand Hex, spread them with Plague of Shadows, then channel Hexstorm. This is preparation-based area damage, unlike the Sorcerer's Hailstorm. Single-target gameplay uses Malediction and Grand Hex to deliberately trigger damaging effects. Further talents may extend or accelerate effects without adding a third curse.

### 6.2 Binder — mastery of lesser entities

Binder's distinctive role is the indefinitely manifested pet, not a collection of entities or an army of permanent summons. The shared Bind Entity ritual remains the only way to replace the persistent binding.

| Spell | Acquisition | Mechanical design |
|---|---|---|
| **Manifest Entity** | Level 10 active Binder | Indefinitely manifests the currently bound lesser entity as a controllable combat pet. One permanent manifestation at most; death of the manifestation does not remove the binding. |
| **Extract Essence** | Proposed advanced talent | Temporarily extracts an entity-specific ability for the Occultist to use. Working design: the entity temporarily loses the corresponding ability while it is extracted. This is an ability interaction, not an approved Essence resource. |
| **Greater Invocation** | Proposed culmination talent | Temporarily channels power from the currently contracted greater entity into the manifested lesser entity, altering or supplementing its abilities and enabling coordinated Binder/pet attacks. Requires an active pact in the working design, not fulfilled obligations. |

The pet should have its own authored attacks, Health and capabilities; attack/follow/stay and ability commands, re-manifestation timing and pet death rules require design. Binder talents may empower pet abilities, interact with the Occultist's afflictions, extract and redirect entity power, share vitality or sacrifice the manifestation without losing the binding. Temporary additional summons are not established.

Entity type and active pact form independent dimensions of Binder gameplay. Illustrative interactions: Pact of Ruin accelerates affliction damage through entity attacks; Blood adds life drain; Torment interacts with conditional damage; Inferno grants area attacks. These are not an approved entity or pact catalogue. Greater Invocation must not grant contractual fulfilment rewards reserved for Pactbound.

### 6.3 Pactbound — mastery of greater entities and contractual fulfilment

Only Pactbound gains additional rewards from fulfilling pact obligations. All other Occultists fulfil them to avoid punishment. The defining rhythm is negotiate, adapt to required spell casts, exploit rewards and invoke the patron's power.

| Spell | Acquisition | Mechanical design |
|---|---|---|
| **Invoke Favour** | Level 10 active Pactbound | After all current pact obligations are fulfilled, invokes an additional pact-specific boon. Working duration: remainder of the active pact. |
| **Entreaty** | Advanced talent; working name | Calls upon the contracted greater entity to perform a pact-specific offensive effect. Each fulfilled obligation reduces its remaining cooldown. |
| **Possession** | Agreed culmination talent | The contracted greater entity temporarily inhabits the Occultist, replacing selected core spells with empowered, mechanically distinct variants determined by the active pact. |

**Entreaty** is the renamed Invocation concept; Invocation is not the intended final name. Entreaty itself remains a working name. Example effects: Ruin damages afflicted targets, Blood drains Health, Torment applies conditional damage. Actual pact-specific effects and cooldown reduction are unbalanced.

**Possession** is not merely a damage multiplier. The Pactbound becomes the vessel, unlike Binder's Greater Invocation where the lesser entity becomes the vessel. A proposed Ruin package replaces Eldritch Wrath with Annihilation (damage dependent on damaging auras), Affliction with Greater Corruption, Blood Offering with Offering of Ruin and Entreaty with Manifest Ruin. These names and replacements are illustrative only. Requiring all obligations to be fulfilled, retaining the underlying pact and not generating additional obligations are proposed activation/lifecycle rules; duration, cooldown, expiry during Possession and obligation interaction with replacement spells need explicit decisions.

Supporting talents may improve negotiation, boon efficacy, obligation handling, Favour and punishment mitigation; none are approved numerical talents yet. **Renegotiate, Dual Covenant and Greater Covenant were rejected as principal milestones.** The baseline does not require a second simultaneous pact or successive obligation lists.

### 6.4 Shared pact, distinct mastery

| | Hexwright | Binder | Pactbound |
|---|---|---|---|
| Principal power application | Damaging effects on enemies | Bound lesser entity | The Occultist and contracted greater entity |
| Obligation reward | None beyond avoiding punishment | None beyond avoiding punishment | Additional reward through Favour and Entreaty |
| Advanced combat | Preparation and AoE propagation | Coordinated pet and caster actions | Adaptive obligation-driven rotation |
| Culmination | Grand Hex | Greater Invocation (proposed) | Possession |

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
| **Core class** | Periodic damage, Conditional damage, Affliction/curse propagation (Plague of Shadows), Lesser-entity binding (world activity) |
| **Specialisation/talent** | Area damage (Hexstorm), Execute / finishing attacks, Persistent ground effects, Combat companions / summons (indefinite manifestation exclusive to active Binder), Poison-based combat |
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

School selection follows the full mechanical toolkit, then names, icons, animations, VFX and audio are authored **last**. The agreed spell names above are retained; their damage schools remain open unless expressly approved. Plague of Shadows is a name, not a blanket requirement that all propagated damage be Shadow. Do not manufacture a Fire spell to fill a Fire slot, or assign a status effect merely from a damage school. Physical damage is not among the eight magic schools.

## 9. Group play, solo play and capability overlap

Provides debilitation, spell interference and conditional utility; summons may support encounters but must not create encounter mechanics only an Occultist pet can solve. Ensure the one permanent manifestation remains readable and scalable in large-scale PvP and does not bypass world or encounter constraints.

Design tests must confirm the class can survive and complete reasonable solo content, and that group encounters can be addressed by **multiple distinct class compositions**. Its unique strengths should be attractive, not required. Equivalent capabilities may differ in cooldown, range, reliability and cost.

## 10. Further consideration required

- Author actual pact definitions, obligation selection/validation, boon and punishment rules, duration mapping, channel/Pressure and lifecycle semantics; determine later pact unlocks.
- Finalise early spell costs, ranks, cast times, damage schools, cooldowns, aura stacking/replacement, and remaining defensive/control coverage.
- Specify Plague of Shadows duration/stack merge and eligible effects, Malediction forced activation, Hexstorm tick eligibility and Grand Hex proc provenance and trigger cadence. Test AoE budgets and boss viability.
- Specify binding eligibility and world ritual, entity-specific abilities and non-Binder benefits, pet lifecycle, specialisation switches and server/network cost; decide Extract Essence and Greater Invocation.
- Define Favour and Entreaty per pact, and Possession requirements, variants and expiration; resolve working Entreaty name and precise talent placement.
- Confirm Mana-only baseline, equipment access and shared stat/Pressure contract. Essence is not approved. Preserve functional redundancy in groups.
- Reconcile parent Class Design PDD's older Occultist summary and capability matrix in a subsequent documentation pass; no runtime migration is implied here.

## 11. Design acceptance criteria

1. Before level 10 the shared kit demonstrates reliable direct and periodic offence, a single conditional curse, Health/Mana trade-off, a pact and control. At level 10, the shared binding activity and selected specialisation introduction are available under the normal acquisition rules.
2. Pacts are class-wide; channel duration affects binding duration, fresh obligations come from the pact-specific pool, and ordinary successful fulfilment only avoids punishment. Only Pactbound gains further rewards.
3. An Occultist has at most one persistent bound lesser entity; changing it requires a new world binding. Only active Binder can maintain its indefinite combat manifestation.
4. The baseline curse limit is one, increased to at most two by the Hexwright talent. Affliction is separate. Malediction triggers Affliction and damaging curses without consuming their duration.
5. Plague of Shadows is shared and can spread Grand Hex in addition to Affliction and curses; propagation respects curse limits. Hexstorm damage is per eligible debuff, per target, per tick and requires setup.
6. The milestone progression distinguishes Hexwright aura manipulation, Binder entity manipulation and Pactbound contractual rewards and Possession; capstones alter gameplay, not just throughput. Validate provisional effects before implementation.
7. Normal solo and group encounters remain viable without compulsory class composition, excessive conditional-trigger reliance, recursive proc loops or excessive summon/network burden. Exact spell parameters and role balance need separate approval.
