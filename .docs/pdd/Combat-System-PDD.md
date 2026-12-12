# Ninth Age — Combat System Product Design Document

**Status:** Authoritative design reference  
**Project:** Ninth Age  
**Scope:** Core real-time combat, targeting, spatial execution, casting, auto-attacks, hit/avoidance/mitigation, healing, auras, buffs/debuffs, crowd control, threat, death and combat feedback  
**Last updated:** 2026-12-12

---

## 1. Purpose and Authority

This document defines the intended core combat model for **Ninth Age**.

It is the authoritative product-design reference for:

- the baseline real-time MMORPG combat model;
- hard targeting and spatial ability execution;
- movement, facing, range and line-of-sight rules during combat;
- casts, channels, interrupts, cooldowns and the global cooldown;
- auto-attacks;
- hit, critical, avoidance, mitigation, blocking and absorption;
- healing resolution where it interacts with combat;
- ongoing auras, buffs, debuffs and periodic effects;
- crowd-control representation;
- threat and taunting;
- basic death and resurrection behaviour;
- combat feedback and information requirements;
- combat-relevant server authority and latency-tolerance requirements.

The following are owned primarily by other documents:

- class fantasies and class-wide mechanics — [Class Design PDD](Class-Design-PDD.md);
- detailed ability/talent acquisition and loadouts — [Abilities and Talents PDD](Abilities-and-Talents-PDD.md);
- exact stat curves and progression — [Character Stats and Progression PDD](Character-Stats-and-Progression-PDD.md);
- equipment power and itemised combat stats — [Items, Equipment and Loot PDD](Items-Equipment-and-Loot-PDD.md);
- NPC aggro/perception and encounter scripting beyond the threat baseline — [AI and Encounter Behaviour PDD](AI-and-Encounter-Behaviour-PDD.md);
- detailed player death recovery, graveyards, corpse handling and persistent respawn rules — the appropriate World/Persistence PDDs;
- PvP-specific crowd-control, diminishing-return or balance rules — [PvP PDD](PvP-PDD.md).

Where existing implementation conflicts with this document, this document takes precedence until deliberately revised.

---

## 2. Design Pillars

### 2.1 Hard-target MMORPG combat is the foundation

Ninth Age is not an action-combat MMO.

A selected friendly or hostile unit remains the normal reference for combat. Players should be able to read crowded party and raid encounters, identify targets, understand cast states and execute rotations without manually aiming every attack.

Spatial mechanics are layered **on top of** hard targeting rather than replacing it.

### 2.2 Spatial execution matters selectively

Abilities may use:

- hard single targets;
- hard-target-centred area effects;
- ground targeting;
- self-centred area effects;
- directional cones;
- lines and cleaves;
- charges and leaps;
- placed objects;
- traps, wards, totems and similar world-space effects;
- selected physically simulated projectiles or skillshot-like mechanics.

Free aiming should be a deliberate property of particular abilities, not the default combat model.

### 2.3 Combat must tolerate ordinary MMORPG latency

Ninth Age should not rely on frame-perfect defensive timing.

Facing, range, positioning and anticipation may matter, but ordinary combat should remain reliable under realistic network latency.

Examples of appropriate active defence include:

> Block the next eligible attack received within the next 4 seconds.

rather than requiring a player to press Block within a tiny impact window.

### 2.4 Class identity must remain visible in combat state

Ongoing effects should retain the identity of the class and ability that created them.

The combat system must not reduce distinctive class mechanics to a small shared vocabulary such as generic Burning, Poisoned or Chilled conditions.

A Sorcerer effect and an Occultist effect may both deal periodic Fire damage while remaining visibly and mechanically separate authored auras.

### 2.5 Group composition must matter beyond raw damage

Classes must provide meaningful group value beyond personal damage output.

Party buffs, defensive utility, resource support, control, encounter utility and other class-specific contribution are legitimate and important parts of group composition.

The answer should not be to give every class an interchangeable generic percentage-damage aura.

### 2.6 Content should be authored; mechanics should be reusable

A named ability or aura should usually be an authored data object.

Reusable hard-coded effect handlers should implement mechanics such as:

- damage;
- healing;
- stat modification;
- resource modification;
- absorption;
- control;
- aura application/removal;
- threat manipulation.

Designers should compose abilities and auras from these primitives rather than require one bespoke runtime class per spell or aura.

---

## 3. Core Combat Model

Ninth Age uses **real-time, server-authoritative, hard-target MMORPG combat**.

The player may maintain a selected target while moving and looking independently of that target.

Target selection does not force:

- camera facing;
- movement direction;
- character facing;
- automatic character rotation except where a particular ability deliberately does so.

An ability determines whether it needs:

- a selected unit target;
- a world position;
- a direction;
- no external target;
- a placed world object;
- another explicitly authored targeting form.

The combat engine validates the authored targeting requirements when the action executes.

---

## 4. Targeting Forms

The ability system must support at least the following combat targeting shapes.

### 4.1 Single target

A conventional hard-targeted friendly or hostile unit.

### 4.2 Target-centred area

A hard target is selected and becomes the centre/anchor of an area effect.

### 4.3 Ground target

The player selects an eligible world position.

The server validates:

- maximum range;
- valid terrain/world position;
- line of sight where required;
- any authored placement restrictions.

### 4.4 Self-centred area

The effect originates from the caster.

### 4.5 Directional cone

The effect is projected from the caster according to character facing.

### 4.6 Line / cleave

The effect occupies an authored line, strip or forward cleave region.

### 4.7 Charge / leap

The action combines targeting with authored movement.

The destination may be:

- a target;
- a point;
- an offset relative to a target;
- another explicitly authored destination.

Movement and collision validation remain server-authoritative.

### 4.8 Placed objects

Abilities may create world-space combat objects such as:

- traps;
- wards;
- totems;
- rifts;
- consecrated areas;
- deployables;
- other authored anchors.

The object's ownership, lifetime, area and interaction rules belong to the ability definition/system using it.

### 4.9 Physical projectiles

Some ranged effects may use actual travelling projectiles where spatial interaction is part of the mechanic.

A physical projectile may be authored to:

- collide with terrain;
- collide with valid targets;
- pierce targets;
- home;
- be intercepted;
- trigger at a destination;
- produce a trail or area effect.

This is distinct from a conventional hard-target ranged spell whose result is logically resolved and merely represented visually by a projectile.

Physical projectile simulation should be used selectively.

---

## 5. Movement During Combat

Movement is generally permitted during combat.

Whether movement is permitted **during a cast or channel** is authored per ability.

### 5.1 Mobile abilities

Instant abilities normally allow ordinary movement.

Some cast-time/channelled abilities may explicitly allow movement while casting.

This should be part of class and ability identity rather than a universal caster privilege.

### 5.2 Stationary abilities

Some abilities require the caster to remain stationary.

Starting meaningful movement during such a cast interrupts it.

The implementation may use small movement tolerances to avoid cancelling casts because of network/physics jitter.

### 5.3 Cast Pressure, not damage pushback

Incoming attacks never extend cast times. Successful eligible attacks against an active cast accumulate class-specific Cast Pressure (see §8.5). Explicit interrupts, displacement and control remain separate.

## 6. Facing

Facing is a real combat rule.

It should matter where it adds tactical meaning, without requiring precision more appropriate to an action game.

### 6.1 Offensive facing

Abilities may require the target or execution area to be within an authored frontal arc.

Typical direct melee attacks should require broadly correct facing rather than exact aim.

Directional cones, cleaves and similar abilities naturally use facing as part of their geometry.

### 6.2 Defensive facing

Normal **Parry** and **Block** opportunities require the attacker to be within the defender's frontal 180-degree horizontal arc (90 degrees either side of forward, inclusive), using server-accepted facing and positions when the attack resolves. **Dodge** is omnidirectional. A directional opportunity cannot qualify without a valid attacker direction. Individual abilities may explicitly author a different facing requirement.

### 6.3 Exact arcs

Offensive frontal arc widths remain authored balance parameters. The initial default defensive arc for Block and Parry is 180 degrees; individual ability overrides and later tuning must remain explicit.

They should be generous enough to tolerate latency and ordinary character-control imprecision.

---

## 7. Range, Deadzones and Line of Sight

### 7.1 Authored range

Every ranged ability may define its own maximum range.

Melee abilities use the game's standard melee interaction range unless explicitly exceptional.

### 7.2 No weapon-specific normal melee reach

Normal dagger, sword, mace, axe, polearm and other melee weapon categories do **not** receive different baseline melee ranges.

The potential flavour benefit is not worth the latency/frustration cost in an MMORPG.

Specific abilities may still author unusual geometry or increased reach where that is the actual mechanic.

### 7.3 Minimum range / deadzone

Abilities may define a **minimum range**.

This is particularly appropriate for selected Bow/Crossbow abilities.

The deadzone is an ability rule, not a universal property of every ranged action.

### 7.4 Close-range bonuses

Abilities may also reward intentionally collapsing distance.

Examples include:

- guaranteed critical hit when cast within an authored close-range threshold;
- increased damage at close range;
- altered secondary effects.

These are authored ability mechanics.

### 7.5 Line of sight

Abilities that require line of sight must be blocked by deliberate combat/world geometry.

Decorative micro-geometry should not unpredictably invalidate combat casts.

The server validates line of sight at the relevant execution point.

### 7.6 Range validation timing

Range may be validated:

- when an action begins;
- during a channel;
- when an action completes;
- when a physical projectile impacts;
- at more than one of these stages where required.

The exact stages are properties of the ability/targeting model.

Latency buffers may be applied to server range validation, but must not permit obviously invalid casts.

---

## 8. Casting, Channels and Action Execution

Abilities may be:

- instant;
- cast-time;
- channelled.

### 8.1 Cast lifecycle

A cast-time action has, conceptually:

1. activation/validation;
2. cast start;
3. optional ongoing validation;
4. cast completion;
5. effect resolution.

An interrupted cast does not reach normal completion.

### 8.2 Channelling

A channel may execute one or more effects at authored intervals/ticks.

Channel effects may require the target to remain valid throughout the channel.

### 8.3 Resource costs

Resource costs may occur at authored phases such as:

- cast start;
- cast completion;
- channel tick.

Interrupted-cast refund behaviour may be authored.

### 8.4 Interrupts

Hard interrupts explicitly stop an interruptible active cast/channel.

Abilities may be authored as:

- interruptible;
- uninterruptible;
- interruptible only under particular conditions;
- vulnerable to displacement/control rather than a normal interrupt.

Interrupt design should produce encounter mechanics rather than every cast being solved identically.

### 8.5 Cast Pressure

Cast Pressure is server-authoritative, transient, per active cast; it is not a persistent resource, generic concentration stat or cast-time knockback. It begins at zero, accumulates additively from eligible incoming attacks while casting and resets on resolution, cancellation or interruption.

The **incoming attack** determines its Pressure contribution, not damage magnitude, critical outcome, recipient Health or recipient cast time. Baseline contribution is one percentage point per second of the attack's unmodified authored duration: a 3-second weapon swing contributes 3 percentage points; a 4.5-second spell cast contributes 4.5. Abilities may author explicit overrides. Instant attacks require authored contributions; misses contribute zero; crits do not inherently add extra Pressure; periodic damage contributes none by default unless authored. Haste shortens actual timings but does not reduce the base contribution.

| Recipient class | Effect on cast resolution |
|---|---|
| Sorcerer | Additional miscast probability |
| Votary | Reduced damage/healing magnitude on eligible casts (spec application open) |
| Occultist | Increased resource cost on resolution |
| Wildspeaker | Reduced damage/healing magnitude (provisional) |
| Wayfarer | Additional miss probability, independent of ordinary hit cap |
| Mystic | Open; no inherited consequence assumed |
| Exemplar, Agent | No Cast Pressure penalty |

Default conversion is 1:1 (e.g. 11.1% accumulated Pressure gives 11.1 percentage points of miscast/miss probability, or 11.1% reduced output/increased cost), subject to class-specific coefficients and caps to be tuned. Accumulate linearly; no diminishing-return curve is required initially. A Sorcerer miscast consumes normal cost but produces no effect; an Occultist must be able to pay the increased final cost or the cast fails. Votary/Wildspeaker pressure reduces raw healing before Injury removal and Health restoration. Instant recipient actions are unaffected; channel handling, exact caps, cost/cooldown details and multi-target/absorption edge cases require explicit design. Talents/auras may modify Pressure; no equipment Pressure Resistance stat.

## 9. Global Cooldown and Individual Cooldowns

Ninth Age uses a conventional global cooldown.

The current baseline configuration is:

> **Global Cooldown: 1.0 second**

The exact number remains tuneable, but the single-GCD model is the design baseline.

### 9.1 GCD participation

Each ability explicitly authors whether it triggers the global cooldown.

Abilities that do not trigger the GCD must be intentionally designed as such.

### 9.2 Individual cooldowns

Abilities may have individual cooldowns.

Haste is a flat percentage modifier from abilities, auras or talents, never equipment or a level-scaled rating. Where applicable, timing = base timing / (1 + Haste). Individual cooldowns, GCD and periodic timing are separate authored decisions, not automatically modified by Haste.

Aura-granted Haste is authored as a persistent `AuraEffect_Haste` component (§20), not a Haste field on `AuraDefinition`. Each component supplies nonnegative flat percentage points per accepted stack; contributions are additive, including from distinct aura instances. Derive the contribution from the authored effects and current accepted stacks and register or replace the existing instance-specific Haste modifier source. Refresh and partial stack expiry update that source; removal clears it. Preserve the existing applicable timing rules, stacking modes, permitted persistent restore and client projection. Do not introduce a Haste stat, a separate timer or a second modifier registry.

### 9.3 Charges

Abilities may use cooldown charges where authored.

### 9.4 Cooldown interaction

The global cooldown and individual cooldowns are separate.

An ability normally needs both its own cooldown/charges and any applicable GCD to permit activation.

---

## 10. Auto-Attacks

Auto-attacks are server-controlled recurring weapon attacks against the actor's selected combat target.

The current implementation provides the correct baseline direction:

- auto-attacks do not trigger the global cooldown;
- they execute through the ordinary spell/effect infrastructure;
- they wait when the target is out of range rather than cancelling the auto-attack state;
- their swing/cooldown period may scale with Haste;
- they stop when there is no valid target or the actor can no longer attack;
- NPCs may chase toward auto-attack range through their AI/movement system.

Normal melee auto-attacks use the standard melee range rather than weapon-category-specific reach.

For weapon auto-attacks, let P be the applicable Melee, Ranged or Spell Power for the swing and S be the weapon's unmodified authored swing interval in seconds. Raw swing damage before authored modifiers and combat resolution is P * S / 3. Thus a three-second swing deals raw damage equal to Power, and the corresponding uninterrupted unmodified DPS is P / 3. There is no separate authored weapon DPS or base weapon damage term. Use Power once; do not add a derived weapon damage term and then add the same Power again. Haste and other timer changes affect when swings execute, not the base swing interval used for this magnitude calculation. NPC-specific and unarmed attack authoring are not redefined by this weapon rule.

The current implementation pauses auto-attacks while the actor is performing a non-instant cast/channel. This remains the baseline unless the Abilities/Class design later establishes a clear reason for a specific exception.

The basic attack system should be extensible enough to support ranged weapon basic attacks where required by the final class/weapon design.

---

## 11. Attack Types

Combat effects distinguish at least:

- **Melee**
- **Ranged**
- **Spell**

This classification controls which offensive hit/critical statistics and defensive reactions normally apply.

It is separate from the effect's **damage school**.

For example, an ability may be:

- a Melee attack that deals Physical damage;
- a Ranged attack that deals Fire damage;
- a Spell attack that deals Physical damage;
- another explicitly authored combination.

---

## 12. Hit Resolution

For the authored attack category, effective Attack = applicable Melee/Ranged/Spell Attack + Attack vs target creature type. Effective Defence = universal Defence + Bonus Melee/Ranged/Spell Defence matching the incoming attack + Defence vs attacker creature type. Creature bonuses use the authored creature type, not damage school; stacking for multiple creature tags remains an explicit authoring rule to resolve. Do not add another roll for these bonuses.

At parity ordinary hit chance is 100%. Below parity the provisional formula is pHit=0.05+0.95*(A/D)^2 for 0<=A<D; at A>=D, including D=0, pHit=1. Clamp invalid negative values or reject invalid authored stats. A failed proficiency check is **Defended**: contact may still be presented but zero damage, not a literal miss. No independent Hit Rating or level-difference penalty. Explicit misses (e.g. Wayfarer Pressure) remain distinct.

### 12.1 Always-hit effects

Authored effects may bypass the ordinary proficiency check; essential utility such as taunts and interrupts need not inherit damage hit checks. Critical eligibility and other bypass semantics must be explicit.

### 12.2 Resolution sequence

1. Validate target, range, facing and line of sight.
2. Resolve proficiency (Defended or successful attack); resolve conditional critical outcome. These probabilities can share a single outcome roll.
3. Calculate raw normal/critical magnitude.
4. For an eligible landed direct attack, select at most one active defensive opportunity in priority order **Block, Dodge, Parry** (§13). Commit its charge consumption or Dodge preservation immediately, before another attack can select that opportunity. A selected Dodge or Parry fully avoids the attack; a selected Block excludes Dodge and Parry for that attack.
5. If not avoided, apply applicable school Resistance. Apply flat Block prevention if Block was selected, then eligible absorption pools (§16). Periodic damage bypasses active opportunity selection but still uses Resistance and absorption.
6. Apply remaining Health damage, clamped to actually removable Health; retain overkill separately from applied damage. If lethal, clear Injury as part of the authoritative death transition before death callbacks and do not generate Injury from that lethal hit. Otherwise apply eligible Injury generation using actual Health damage (§17).
7. Emit resolved combat events and threat using the resolved amounts; accumulate eligible Cast Pressure according to its authored rules. Pressure eligibility for zero-damage contacts remains open. Publish resolved effects only after the relevant Health/Injury mutations are committed; the death transition clears Injury before death callbacks.

Defended attacks and periodic damage do not consume defensive opportunities. A landed direct attack that resolves to zero damage still selects and consumes an eligible opportunity, subject to Dodge's normal preservation rule. Always-hit bypasses ordinary proficiency only, not active defence or absorption. No passive avoidance selection roll.

---

## 13. Avoidance and Defensive Resolution

Active class abilities grant guaranteed eligible defensive opportunities, not passive Dodge/Parry/Block chances. Default eligibility is:

| Opportunity | Melee | Ranged | Spell | Facing |
| --- | --- | --- | --- | --- |
| Block | Yes | Yes | Yes | Frontal 180 degrees |
| Dodge | Yes | Yes | Yes | Any direction |
| Parry | Yes | No | No | Frontal 180 degrees |

Resolve by attack family, not damage school. Individual ability/effect requirements may further restrict eligibility (including equipment requirements such as a shield); no universal shield requirement is inferred merely from Block. Block is selected first, then Dodge, then Parry. Only one opportunity may resolve per attack, even if a selected Block prevents zero or only part of the damage. Dodge and Parry fully avoid eligible damage. Block reduces damage rather than automatically avoiding it, and replaces Deflection.

Provisional conversions with nonnegative equipment stat R:

- Dodge: preservation probability 0.5*R/(R+150) after a successful Dodge; a preserved opportunity may provisionally be preserved again. No probability to perform an eligible active Dodge. At 100 Dodge, preservation is 20%.
- Parry: remaining auto-attack timer multiplied by 1-0.5*R/(R+100) after successful Parry, only if a swing is pending. At 100 Parry, remaining time falls by 25%. No change to full weapon interval or cooldowns.
- Block: prevent min(Block, remaining damage) after school mitigation and before absorption; one point prevents one damage. At 250 Block, a 1000-damage mitigated attack becomes 750 before absorption.

Reference specialised full-set values at 70: Dodge/Parry 100 (dedicated 200–300), Block 250 (dedicated 500–750). Dodge/Parry are horizontal endgame stats; Block grows with magnitude. Costs assume illustrative three successful opportunities/minute, not an authored universal cooldown. Authored durations, charge counts and exact class opportunity rates require balance validation; selection, consumption and precedence follow §§12.2, 13 and 18. No universal cooldown reduction or damage-driven recovery system.

---

## 14. Critical Hits

Baseline critical probability is 4% conditional on a successful eligible hit; surplus effective Attack yields diminishing additional chance towards a 40% soft ceiling. Provisional formula S=max(0,A-D), pCritGivenHit=0.04+0.36*m*S/(100+m*S), where m is class/specialisation/talent conversion efficiency. Actual per-attempt critical probability is pHit*pCritGivenHit. Conversion efficiency modifies surplus before diminishing returns, not the baseline or final chance. Tooltip wording should communicate excess Attack conversion efficiency.

Standard contemporary endgame target ~10% (S=20,m=1); critical specialists ~20–30% after acquiring level-70 gear (e.g. S=40,m=3.5 gives 25%). Fixed K=100 during levelling is the prototype; gradually unlock class conversion and surplus gear. Entering the next raid tier should lower crit for specialists while they remain hit-capped. Critical Damage is Rare, horizontal and measured in percentage points of critical multiplier; 200% base multiplier is provisional. No separate crit-chance gear rating. Healing critical eligibility and multiplier remain authored/open; healing does not use hostile Attack.

---

## 15. Damage Schools and Mitigation

Seven authored damage schools: Physical, Air, Earth, Fire, Water, Light, Shadow. There are six Resistance stats: Physical, Air, Earth, Fire, Water and Spirit. Physical, Air, Earth, Fire and Water damage use their identically named Resistance; Light and Shadow damage both use Spirit Resistance. Damage-school identity remains distinct; do not introduce separate Light or Shadow Resistance stats. Armour is an equipment category, not a stat. No generic Spell Resistance or full-resist expertise roll. A melee attack can deal Fire damage and uses Melee Attack/Defence with Fire Resistance.

Provisional shared conversion M=R/(R+K); damage after mitigation = raw damage*(1-M). At level 70 K=1500 for every school; 250/500/1000 Resistance yields 14.29%/25%/40% mitigation. During levelling use actual attacker level K(L)=1500*max(0.015,g(L)), with magnitude curve in Character Stats PDD; never increase K with raid tier. Multi-school combination remains open; do not assume highest mitigation is authoritative.

### 15.1 Ability magnitude

For ordinary abilities, raw damage/healing = authored base magnitude + applicable Melee/Ranged/Spell/Healing Power * coefficient, then authored modifiers. Reference ability coefficient = unmodified authored duration / 2.5 seconds (2.5s = 1:1). Instant abilities, channels, periodic, AoE and hybrid effects need explicit coefficient budgets; prototype instant uses base GCD, channels distribute total duration coefficient. Weapon auto-attacks instead use the separate three-second Power reference in §10, with no independent base weapon damage term. Swing replacement must not double-count the replaced auto-attack. Balance full rotations, including simultaneous autos and abilities, rather than assuming equal coefficients ensure equal throughput. Weapon tooltip magnitude must not double-count equipment Power. Haste does not increase base coefficients.

---

## 16. Absorption

Absorption is a consumable defensive pool that removes damage before it reaches Health. It applies to landed direct and periodic damage after Resistance and any selected Block. Avoided or Defended attacks and zero remaining damage do not consume absorption.

### 16.1 Authored pools

Follow the RPE2 absorption model, adapted to real-time aura instances. Author base absorption, explicit stat scaling and damage-school restrictions on each persistent `AuraEffect_Absorb` in the existing aura Components list (§20), not on `AuraDefinition` or a separate absorption list. Register the effect against the aura host when application is committed.

Each absorption effect on an active aura owns its own maximum and remaining capacity, computed from authored base absorption and applicable explicit stat scaling when the aura is applied. Store capacity as absolute damage units in `AuraContext`, keyed by the component GUID within the server aura instance. Subsequent damage consumes remaining capacity, not maximum capacity. Reapplication of the same aura instance recalculates and replenishes its pools, replacing remaining capacity rather than adding to it; ordinary ticks do not replenish them. Separate aura instances (including distinct casters) retain separate pools.

An effect may absorb all damage schools (empty restriction list) or only listed schools. An incoming multi-school effect qualifies when at least one of its authored schools matches the restriction; the pool absorbs the remaining eligible attack magnitude, not an invented division by school. A restricted pool does not match an empty incoming school list. Initial absorption auras use maximum stacks of one and Refresh Duration, not Independent Duration; multiple independent absorption effects on one aura remain supported. Absorption capacity is not multiplied by aura duration.

### 16.2 Consumption

Use only live eligible pools with positive remaining capacity, in deterministic order:

1. School-restricted pools before universal pools.
2. Within each category, soonest absolute expiry first.
3. For equal expiry, ascending server aura instance ID, then authored effect index in the Components list. The component GUID identifies the pool; the index is only an ordering tie-break.

For each eligible pool, absorb the lesser of remaining damage and remaining pool capacity, reduce both by that amount and continue until damage is exhausted or no eligible pool remains. Commit consumption before subsequent attacks or callbacks may reuse a pool. A fully depleted absorption-only aura is removed once all its absorption effects reach zero. Mixed-effect auras retain their other effects and depleted pools cannot absorb again until explicit reapplication; their normal lifetime remains unchanged. Expiry, dispel, death and retirement discard the corresponding remaining pools. No absorption pool or charge state is persisted (§42).

### 16.3 Resolved damage

Retain pre-absorb damage (after Resistance and Block), total absorbed amount and final actual Health damage, with overkill separate. Preserve absorption source provenance and remaining capacity for presentation and relevant combat events. A fully absorbed hit remains a landed hit with zero actual Health damage, without a zero-value Health mutation. Absorbed and overkill damage do not count as Health damage dealt or generate damage-based threat or Injury. Cast Pressure remains governed by its own design decisions. Injury generation and death reset follow §17.

The full resolved-damage result and combat-event ordering, including actual Health damage and the ordering of threat and death callbacks, remain a separate implementation follow-up. The initial absorption implementation must not be treated as completing that contract or authorize a new Injury or event-order rule.

Reference: RPE2 `core/classes/Aura.lua` absorb effect validation and `client/spellcasting/AuraManager.lua` (`rebuildAuraAbsorptionEffectStates`, `compareAbsorptionSources`, `ConsumeAbsorption`, `RemoveDepletedAbsorbAuras`). Reuse Ninth Age's authoritative server aura lifetime rather than RPE2's client-side synchronization architecture.

---

## 17. Healing and Injury

Healing Power governs raw healing magnitude. Injury Healing governs the fraction of raw healing used for additional Injury removal, not a deduction from Health healing. Injury suppresses ordinary Health restoration; it does not reduce maximum Health.

### 17.1 State, generation and cap

Injury is an absolute quantity measured in Health units. Store it as the typed resource `injury` in the existing authoritative actor resource container for Health-bearing combat actors. It starts at zero; a zero capacity disables Injury. Do not introduce a separate Injury manager, stat instance, per-class Injury level table or independent persistence owner.

Let H be effective maximum Health, I current Injury and C the Injury cap. The player cap is initially 100% of H; each NPC has an authored cap fraction of its own effective maximum Health (including zero). Fractions are in [0,1]. Recalculate Injury capacity alongside Health capacity; preserve absolute I when maximum Health changes and clamp to [0,C] only when necessary. Increasing Health does not manufacture Injury or scale its absolute amount. No additional item budget or independent capacity modifier for Injury.

Player critical strikes that land and commit positive nonlethal Health damage generate Injury irrespective of attack family or damage school. Periodic damage does not implicitly become critical or generate player Injury; an eligible actual critical outcome is required. NPC Injury generation is explicitly authored (coefficient zero disables it); the authored eligibility may include ordinary or critical direct attacks and explicitly eligible periodic damage. Do not automatically grant generation to every NPC attack, or invent a periodic critical rule. A source-less damage effect does not implicitly inherit player/NPC generation.

For eligible nonlethal damage, let D be actual Health damage committed after Resistance, active defence, absorption and Health clamping. Use target-wide diminishing returns:

```text
AddedInjury = min(C - I, D * coefficient * (1 - diminishingCoefficient * I / C))
```

If C <= 0, D <= 0, or the attack is not eligible, generation is zero. Clamp the accepted Injury to its cap. No Injury from Defended, avoided, fully absorbed, or overkill damage. A lethal hit clears Injury on death and adds none afterwards, regardless of critical outcome. Injury is reset to zero within the authoritative alive-to-dead transition, before death callbacks/retirement/persistence capture. Keep existing death authority; do not resurrect actors or delay the death transition to generate Injury.

Author global initial balance parameters in Game Configuration rather than hard-coding them in effect implementations:

| Parameter | Initial proposed value |
| --- | ---: |
| Player Injury generation coefficient | 0.25 |
| Player Injury cap fraction | 1.0 |
| Target-wide generation diminishing coefficient | 0.9 |
| Injury Healing conversion ceiling | 0.10 |
| Injury Healing half-saturation constant | 4000 |

Use finite nonnegative generation coefficients, cap/diminishing/ceiling fractions in [0,1] and a finite positive half-saturation constant. Validate authored inputs at their owning definition/configuration boundary. NPC generation coefficients and cap fractions remain individually authored, not derived from level or raid tier. The defaults are initial calibration targets, not fixed balance values for all content.

### 17.2 Active healing and removal

All ordinary positive Health healing, including direct, periodic, self-healing and consumables, suffers Injury suppression. Let B be raw healing after applicable Healing Power, explicit modifiers, sampling, any already-authorized critical magnitude and Cast Pressure, but before Injury suppression or overhealing. Let R be the healer's nonnegative Injury Healing contribution, A the authored conversion ceiling and K the authored half-saturation constant. Use the same pre-heal I and H for both calculations:

```text
HealthHealing = B * clamp01(1 - I / H)
InjuryRemoved = min(I, B * A * R / (R + K))
```

At H <= 0 or for dead targets, ordinary healing/removal is not applied. For positive B and a living target, commit Health restoration subject to missing Health, then remove the separately calculated Injury amount. The removal is independent of actual Health restored, works at full Health or 100% Injury, does not subtract from Health healing, and has no generation diminishing returns. Zero or negative raw healing produces neither ordinary healing nor Injury removal. Preserve fractional resource amounts internally; rounding for combat presentation does not determine Injury state.

For direct delayed effects, snapshot the Injury Healing contribution alongside the existing raw magnitude snapshot; use the target's current Health maximum and Injury at impact. Periodic healing uses source contributions at each resolved tick; if the source is absent, its Injury Healing contribution is zero unless an explicit authored effect supplies removal. Retain the existing periodic stack/raw-magnitude semantics. Self-healing uses the same rules as healing others. Do not introduce new healing critical eligibility or periodic critical rolls as part of Injury; any separately authorized critical heal enters B before suppression. Direct medical removal effects may explicitly remove absolute Injury without restoring Health; they are not subject to Health healing suppression. No ordinary heal or recovery operation implicitly resurrects a dead actor.

With A=0.10, K=4000 and R=800, conversion is 1.667%; reference 600 raw HPS gives 600 Injury removal/minute before availability constraints. Keep raw healing, Injury-suppressed amount, effective Health restored, overhealing and Injury removed distinguishable. Overhealing is the suppressed HealthHealing amount beyond missing Health; Injury-suppressed output is not overhealing. Default healing threat uses actual Health restored, not raw output, overhealing or Injury removed, unless an explicit effect authors another threat rule.

### 17.3 Online recovery and persistence

Injury Recovery is a Rare flat stat from equipment, talents and consumables, measured in units per five seconds; reference ordinary 0–2, specialised 5–10, extreme 15. It operates independently of Health Recovery during both combat states while alive. In the existing authoritative resource regeneration cadence, remove min(I, InjuryRecovery / 5 * elapsedSeconds). There is no intrinsic Injury Recovery, natural decay, combat-exit reset, offline recovery (even for explicitly granted Injury Recovery), or recovery while dead. Do not introduce a second timer or multiply Injury Recovery by a Health-capacity fraction.

Both intrinsic and explicit Health Recovery are multiplied by clamp01(1 - I/H), using Injury and maximum Health at the start of the recovery tick. Apply Health Recovery first, then Injury Recovery; the latter affects suppression on subsequent ticks. Mana Recovery is unchanged. Health Recovery alone cannot remove Injury. Preserve existing Health/Mana recovery cadence and ordinary resource ownership.

Death clears all Injury, and resurrection starts with zero Injury. Ordinary despawn, logout, reconnect, world transfer, server restart and terrain streaming do not clear a living character's Injury. Persist absolute current Injury through the existing typed resource checkpoint/restore path with Unchanged offline policy. Save the cleared Injury and dead state consistently at the applicable authoritative checkpoint; keep the existing accepted checkpoint recovery window. Reconstruct capacity from authoritative Health and cap fraction before restoring and clamping saved Injury. A dead saved character must restore with zero Injury, without becoming alive. Existing pre-Injury characters require an explicit compatibility/migration policy initializing missing Injury to zero; after migration, missing required rows are invalid, not a recurring logout reset. Verify World/Master resource admission, validation and checkpoint contracts before implementing; this design does not itself authorize a database schema change.

Replicate the typed Injury quantity and capacity to the owner and relevant observers using existing resource visibility conventions. Show Injury separately from missing Health, including current Injury, cap and healing suppression relative to effective maximum Health. Ensure accessible medical consumables or active Injury Healing wherever ordinary players acquire Injury.

### 17.4 Sustained pressure

Higher boss Attack increases hits/crits and Injury against undergeared tanks; coefficients need not automatically increase. Test actual contemporary and behind-tier tanks, sustainable healing rotations and burst clusters. Player critical stacking and healer resource exhaustion create attrition; Defence, active defences, Injury Healing and limited Injury Recovery provide counterplay. Do not treat mean removal greater than mean generation as proof that transient Injury never occurs.

### 17.5 Resolution examples

Using the initial parameters and H=C=10000 unless stated otherwise:

- At I=0, 1000 actual nonlethal Health damage from an eligible critical hit adds 250 Injury. If 1000 pre-absorb damage loses 400 to absorption, only 600 applied Health damage contributes, adding 150 Injury.
- At I=9000, 1000 eligible actual damage adds 47.5 Injury. At I=9995, 1000 eligible damage is capped to 5 added Injury.
- A lethal 1000 incoming damage against 200 remaining Health applies 200 Health damage, records 800 overkill and clears Injury to zero; it cannot re-add Injury after death.
- At I=4000, B=1000 and R=800, HealthHealing=600 and InjuryRemoved=16.667. If only 100 Health is missing, restore 100, record 500 overhealing and 400 suppressed output, and still remove 16.667 Injury. At full Health, restore zero and still remove 16.667. At I=H, restore zero and still remove 16.667. At R=0, no Injury is removed.
- At I=4000, increasing H to 12000 leaves I unchanged and reduces suppression to 33.333%; reducing H to 3000 with C=3000 clamps I to 3000, giving 100% suppression.
- At I/H=0.4, raw Health Recovery of 20/s yields 12/s; Injury Recovery of 10 per five seconds removes 2/s independently. The next recovery tick reads the updated Injury. Mana Recovery is unaffected.
- Logging out or transferring with 4000 Injury and returning after an hour retains 4000 (subject only to reconstructed cap); dying instead clears it, and resurrection starts with zero.

---

## 18. Active Defence

No universal twitch controls or frame-perfect defensive windows. Class abilities grant latency-tolerant guaranteed opportunities through authored aura/effect rules, for example block the next eligible attack received within four seconds or parry the next melee attack within three seconds. Keep class identity and authored cooldowns. No itemised general cooldown reduction or passive avoidance RNG.

Each active defensive grant is a persistent `AuraEffect_ActiveDefence` component on the aura (§20). Author the defence type, positive integer maximum charge count, attack-family eligibility and facing restrictions on the effect; author the duration and stacking policy on the containing aura. Store remaining charges in `AuraContext` by component GUID within the active server aura instance, separately from ordinary aura stacks. Reapplication replenishes charges to the authored maximum and refreshes the lifetime according to the authored refresh policy; ordinary aura ticks and consumption do not replenish or extend them. For the initial charge-based grants use Refresh Duration; do not infer per-stack independent timers or charges from ordinary stacking. Distinct casters' aura instances remain independent.

Use §13 eligibility and priority at damage resolution. Among eligible grants of the selected type, use soonest expiry first, then ascending aura instance ID and authored effect index. Consume exactly one charge immediately upon selection, even for zero-damage landed direct hits. Defended attacks, periodic damage and ineligible attacks consume none. A successful Dodge may preserve that charge according to §13 (including subsequent preservation of the same charge); preservation does not refresh its expiry. Successful Parry reduces only the remaining pending auto-attack swing timer by the §13 factor, quantized to server ticks by rounding the remaining duration upward; no pending swing means no timer adjustment. Block is flat prevention after Resistance and excludes lower-priority opportunities on the same attack.

An exhausted grant is immediately ineligible for subsequent attacks, even when aura removal must be deferred by server simulation scheduling. Remove a depleted defence-only aura once all its defensive charges are exhausted; mixed-effect auras retain unrelated effects until normal expiry or removal. If an aura carries both defensive grants and absorption pools only, remove it when all of those grants and pools are exhausted. Explicit aura expiry or dispel removes remaining charges/pools. Defence and absorption grants use RuntimeOnly persistence and clear on target death, logout, world transfer or actor retirement; ordinary terrain streaming does not clear them while the same actor remains active. They do not inherit persistent aura policy from duration.

Track active grant/pool state in the existing authoritative aura lifecycle (§20); do not introduce independent duplicate lifetime timers. The authored component index is an ordering tie-break, not the identity of the grant. Expose remaining charges and absorption capacity through appropriate aura presentation, not an additional passive ActorStat or independent replicated stat.

---

## 19. Aura System — Core Principle

The combat system does **not** use a generic condition layer for ongoing combat states.

There is no requirement for an ability to reduce itself to a shared player-facing state such as:

> Deals Fire damage and applies Burning.

Instead:

> **Every meaningful ongoing player-facing combat state (buff or debuff) is represented by an individually authored AuraDefinition, composed of reusable typed aura effects.**

`AuraDefinition` is the container for the aura's identity, presentation, common lifetime and stacking policy, components and triggered behaviours. The active instance identifies its caster/source and host target. Mechanic-specific values belong to the typed effect components, not to the containing definition. An aura may combine several effects under one name, icon and tooltip identity; it is not itself a damage, healing, absorption, defence or stat-modifier effect.

Adding a combat mechanic should extend the reusable effect types, not add a dedicated field, list or authoring tab to `AuraDefinition` for that mechanic. Haste, active defence and absorption use the same component authoring system as damage and healing.

The architecture follows the successful RPE2 model, adapted from turn-based timing to real-time timing.

This does **not** remove unrelated predicate/requirement frameworks such as ConditionDefinition where they are used for item equip requirements or other non-aura validation. It removes the concept of a generic **combat-status condition layer** standing in for authored auras.

---

## 20. Aura Data Model

An authored aura must contain, conceptually:

### Identity

- definition ID;
- display name;
- icon;
- description/generated tooltip data;
- beneficial/debuff presentation state where required;
- optional metadata tags.

### Lifetime

- duration;
- tick interval where periodic;
- maximum stacks;
- stacking behaviour;
- persistence policy.

### Components

Use the existing ordered `AuraDefinition.Components` collection of `AuraComponent` entries. Each entry has a stable component GUID, an authored phase, a target definition and a typed `AuraEffectDefinition` payload. Each persistent component has a nonempty GUID unique within its definition. A component's authored index is used for deterministic ordering where required; its GUID identifies its runtime state within the aura instance. Multiple components of the same effect type remain independently authored.

Separate reusable effects into two categories:

- **Immediate effects (`AuraImmediateEffectDefinition`):** execute against their evaluated targets when the authored phase is dispatched, such as damage or healing. Supported phases include On Apply, On Tick, On Expire and On Dispel. Preserve existing phase and target semantics.
- **Persistent effects (`AuraPersistentEffectDefinition`):** establish a contribution or mutable effect state when the aura application is committed, maintain it for the accepted instance lifetime, and clear it before removal callbacks. Initial persistent effects are authored as On Apply components targeting the aura host. On Apply denotes registration for these effects, not phase execution; they are not tick-executed and do not implement an empty `Execute` method. Validate their authored configuration, phase, host targeting and lifetime requirements before application is accepted.

Initial persistent effects are `AuraEffect_Haste` (flat Haste per accepted stack, §9.2), `AuraEffect_ActiveDefence` (independent charges, §18) and `AuraEffect_Absorb` (independent maximum/remaining pools, §16). A mixed aura may contain immediate and persistent effects together.

### Runtime ownership

`ServerAuraManager` owns the authoritative aura instance and `AuraContext`; the existing ECS aura element owns expiry/progression and the existing mutation queue controls deferred application/removal. Store mutable persistent effect state in `AuraContext` under the component GUID within that instance. Do not store charges, remaining capacity or other mutable instance state on a shared definition. No second authoring collection, parallel authoritative registry, per-actor cache or duplicate lifetime timer is introduced.

At committed application or reapplication, establish or replace persistent state using accepted stacks and any required source snapshot before immediate On Apply effects and callbacks. An unaccepted or stale application must not change existing state. Ordinary ticks do not replenish consumable state. Eligibility and consumption use live, unexpired instances and immediately exclude exhausted effects or pending retirement; commit consumption before callbacks can reuse the same state. Clear persistent contributions and state before expiry, dispel or other removal callbacks, respecting the existing authoritative lifecycle and queue.

Haste is a derived contribution, not a mutable pool: reuse the existing instance-specific spell modifier source and accepted stacks for application, stack changes, restoration and removal. Reconstruct the client contribution from existing aura snapshots; no new Haste payload or client authority is required. Defence and absorption state are RuntimeOnly (§42); present their remaining values through aura presentation, not new passive or replicated ActorStats.

A depleted aura containing only consumable defence/absorption components and no other behaviour is removed once all charges and pools are exhausted. If the aura contains other effects or triggered behaviour, depletion alone must not remove those unrelated contributions; the aura retains its ordinary lifetime. The containing aura still follows its authored lifetime and applicable death/retirement rules. This adapts RPE2's typed effect collection and per-effect state to Ninth Age's real-time server ownership, not its turn timers or client-side synchronization.

### Triggered events

An aura may also listen to combat events and execute reusable effects in response.

This is separate from its ordinary periodic/persistent components.

---

## 21. Reusable Aura Effects

Aura behaviour should be assembled from reusable effect implementations.

The system should support effect types such as:

- Damage
- Heal
- Absorb
- Stat
- Resource
- Control
- Apply Aura
- Remove Aura
- Dispel / Remove by tag
- Threat modification/manipulation where required
- additional reusable primitives introduced by genuine content needs.

An aura-specific runtime class should **not** be created merely because an aura has a particular name.

For example, there should be no need for:

- LivingFlameBehaviour.cs;
- AshenCorruptionBehaviour.cs;
- MoltenArmourBehaviour.cs.

The named aura supplies data to reusable effect/event handlers.

If a genuinely new mechanic cannot be expressed by existing primitives, the preferred solution is to add a new **reusable** effect/event primitive rather than hard-code one named aura.

---

## 22. Periodic Auras

Each aura may define its own:

- total duration;
- periodic tick interval;
- periodic effect magnitude;
- scaling;
- damage school(s);
- stack behaviour.

This allows two superficially similar DoTs to remain mechanically distinct.

Illustrative example:

> **Living Flame**  
> 12-second duration, 2-second tick interval, Fire periodic damage.

Illustrative example:

> **Ashen Corruption**  
> 18-second duration, 3-second tick interval, Fire/Shadow periodic damage.

Both use the same reusable periodic Damage effect implementation.

They remain different aura definitions with independent identity and balance.

One aura-wide tick interval is the baseline. Per-component periodic intervals should only be added if future content demonstrates a genuine need.

---

## 23. Aura Runtime Identity and Ownership

Runtime aura identity must incorporate:

> **Aura Definition + Caster + Target**

This follows the RPE2 principle.

Two Sorcerers applying the same aura to the same target therefore create separate owned contributions unless that aura's explicitly authored stacking rules say otherwise.

This is required for:

- personal duration tracking;
- damage attribution;
- healing attribution;
- threat attribution;
- refreshing the correct player's aura;
- talent triggers;
- dispels;
- combat logging;
- multiple players of the same class.

The runtime must always be able to identify the original aura caster/source.

---

## 24. Aura Stacking

The current Ninth Age Condition_Stack and Condition_Extend concepts are removed from the canonical combat design.

Stacking behaviour should describe the aura itself, not a supposed condition category.

The baseline stacking modes should remain simple and content-driven.

At minimum, the system must support:

- **Refresh Duration** — reapplication refreshes the owned aura's duration, adding stacks where the aura supports stacks.
- **Independent Duration** — stacks/applications that require independent expiry can track their own remaining duration.

Additional stacking modes should only be introduced when a real authored mechanic requires semantics that cannot be expressed cleanly with these modes.

Maximum stack count is authored by the aura.

---

## 25. Aura Tags

Aura tags are optional metadata.

They have **no automatic combat meaning** merely because a tag exists.

Examples might include:

- sorcerer;
- occultist;
- curse;
- fire_dot;
- bleed;
- poison;
- class_buff.

A talent or ability may explicitly query a tag.

Examples:

> Deal additional damage for each of your active auras tagged curse.

> Remove one aura tagged poison.

> Increase damage dealt by your auras tagged fire_dot.

Tags therefore provide reusable categorisation without replacing named aura identity.

There is no invisible generic Burning/Poisoned/Chilled state inferred unless an explicitly authored mechanic deliberately asks for such a tag/category.

---

## 26. Aura Combat Events

Auras may react to combat events.

This is a core part of the reusable architecture and should follow the RPE2 model.

An authored aura event should be able to specify:

- triggering combat event;
- optional chance;
- optional event filters;
- trigger target;
- one or more reusable effects.

Examples:

> When the aura target is hit by a melee attack, deal Fire damage to the attacker.

> When the aura caster deals Shadow damage, restore a resource.

> When the aura target blocks, apply another aura.

> When this aura's periodic damage critically hits, trigger an effect.

### 26.1 Event provenance

Combat events produced by aura effects must carry enough provenance for talents and other mechanics to identify the source.

At minimum, an aura-produced combat event should make available:

- AuraDefinition;
- runtime aura instance ID/key;
- aura caster;
- aura target;
- source spell where applicable;
- source aura component/effect;
- event type;
- resolved amount;
- damage/healing school/type where relevant;
- critical/avoidance/block result where relevant.

This enables mechanics such as:

> When **your Living Flame** deals damage, restore Health equal to 10% of the damage dealt.

without bespoke code for Living Flame.

---

## 27. Buffs and Debuffs

Buffs and debuffs are **auras**.

A beneficial or harmful effect keeps its own authored identity rather than becoming a generic combat condition.

Examples include:

- class buffs;
- personal defensive buffs;
- damage-over-time effects;
- healing-over-time effects;
- curses;
- poisons;
- bleeds;
- stat reductions;
- crowd-control effects.

The aura's presentation metadata determines whether it is displayed as beneficial/harmful where appropriate.

---

## 28. Dispel and Aura Removal

Aura removal must be able to target:

- an exact aura;
- one or more auras matching an authored tag;
- a limited number of matching auras where required;
- all matching auras where required.

Dispel/removal mechanics operate on the named aura instances.

The system should not require a parallel generic-condition object to make cleansing work.

On-dispel aura components/events may execute when the aura is removed specifically by a dispel mechanic.

Natural expiration and dispel are distinct removal causes.

---

## 29. Bespoke AuraBehaviour Classes

The current AuraBehaviour ScriptableObject layer is not the desired canonical architecture for normal aura authoring.

Existing bespoke behaviours such as:

- Heal Attacker On Hit;
- Damage Host On Hit;

should be replaced by data-driven aura events plus reusable effects.

AuraBehaviour should be phased out rather than becoming a place where one-off spell logic accumulates.

A genuinely novel reusable mechanic may justify a new reusable effect/event handler, but not a named one-off behaviour class for ordinary content.

---

## 30. Crowd Control

Crowd control is represented through individually authored auras containing reusable **Control** effects.

There is no generic condition object called Stunned, Rooted, etc. that replaces the authored aura.

For example:

> **Hammer of Judgment**  
> Aura containing a Control effect that prevents actions/movement as authored.

The engine understands the reusable control primitive; the player sees the actual aura that caused it.

Reusable control capabilities may include:

- stun;
- root;
- silence;
- fear/forced movement where supported;
- incapacitation;
- movement-range restriction;
- forced-hit vulnerability;
- break on damage;
- other explicit control flags/mechanics.

Boss/elite immunities and encounter-specific control rules are authored through NPC/encounter systems.

PvP diminishing returns, if adopted, belong to the PvP PDD rather than being assumed globally.

---

## 31. Class and Party Buffs

Party buffs are an important part of group composition.

The design goal is:

> **Every class should provide meaningful group value that is not reducible to its personal damage output.**

This value may come from:

- offensive buffs;
- defensive buffs;
- healing support;
- resource support;
- resistances;
- mobility;
- control;
- protection;
- encounter utility;
- class-specific mechanics;
- other authored contribution.

These should normally be **named class auras**.

They should not be flattened into generic shared states merely to simplify implementation.

The combat system must permit multiple classes to provide distinct, useful party contributions.

---

## 32. Threat — Core Model

Threat follows the successful RPE2 model, adapted to real-time combat.

Every hostile NPC maintains its own threat table.

Each threat entry associates an eligible hostile actor with accumulated threat against that NPC.

### 32.1 Default target selection

In ordinary threat-driven AI, the NPC chooses the valid hostile actor with the highest threat.

When threat is tied, deterministic tie-breaking should use:

1. distance;
2. stable actor/network identity.

Encounter AI may explicitly override ordinary threat targeting for particular mechanics.

### 32.2 Damage threat

Damage threat is based on **actual Health damage applied**, after mitigation and absorption.

Default formula:

> **Damage Threat = Effective Health Damage × Effect Threat Coefficient × Threat Generated modifier**

Overkill beyond actual removable Health does not create additional applied-damage threat.

### 32.3 Threat coefficient

Damage effects may author a threat coefficient.

Typical intent:

- ordinary damage ≈ 1.0 baseline;
- lower-threat abilities < 1.0;
- high-threat/tank attacks > 1.0.

Exact coefficients belong to ability balance.

### 32.4 Threat Generated

Actors may have a **Threat Generated** modifier/stat.

This allows:

- tank stances;
- temporary buffs/debuffs;
- specialised abilities;
- encounter mechanics

to alter all appropriate threat generated by that actor.

Threat Generated is not a normal routine item-budget stat, consistent with the Items PDD.

### 32.5 Healing threat

Effective healing generates threat.

Default formula:

> **Healing Threat = Effective Healing × Healing Threat Coefficient × Threat Generated modifier**

The default healing-threat coefficient is **0.5** unless an effect specifies otherwise.

Overhealing, Injury-suppressed healing and Injury removal generate no normal healing threat; only actual Health restored contributes unless explicitly authored otherwise.

Healing threat is applied to hostile NPCs for which the healing action is relevant to the active engagement, rather than magically aggroing unrelated creatures across the world.

### 32.6 Periodic effects

Periodic damage/healing uses the same threat rules per resolved tick.

### 32.7 Flat and special threat

Abilities may explicitly add, reduce, transfer or otherwise manipulate threat where a class or encounter mechanic requires it.

These are authored mechanics rather than hidden exceptions.

---

## 33. Taunt

Taunt is a **temporary hard target override**.

While a valid taunt is active:

- the affected NPC prioritises the taunting actor regardless of normal threat ranking;
- ordinary threat continues to exist underneath the taunt.

When the taunt expires:

- the NPC returns to normal target selection from its threat table.

Taunt does not need to permanently rewrite the target's threat to the top value merely to create the forced-target behaviour.

An encounter may make a creature immune to taunt or otherwise alter taunt behaviour.

---

## 34. Threat Lifetime

Threat does not normally decay during an active engagement.

Threat is cleared when the relevant NPC:

- dies;
- fully resets/leaves combat;
- is otherwise explicitly reset by encounter logic.

Entering combat/aggro establishes whatever initial threat entry is required for the NPC to engage its initial target.

Exact perception and aggro-acquisition rules belong to the AI and Encounter Behaviour PDD.

---

## 35. Combat State

Actors may enter an **in-combat** state when participating in an active hostile engagement.

Combat state can be used by:

- abilities;
- regeneration rules;
- interaction restrictions;
- UI;
- encounter logic.

The exact grace period for leaving combat is a tuning/AI rule.

Combat state must not be determined solely by whether the player currently has a selected hostile target.

---

## 36. Death

An actor reaches the dead state when Health reaches zero unless an explicit mechanic prevents that death.

On death:

- active casting stops;
- auto-attacking stops;
- ordinary combat actions become unavailable;
- the actor is no longer a normal valid living target;
- threat-driven enemies no longer select the dead actor as an ordinary combat target;
- abilities explicitly allowed to target dead actors may still do so.

World-level corpse, graveyard and respawn behaviour is owned outside this PDD.

### 36.1 Resurrection

Resurrection is an authored ability/effect that targets a dead actor.

The final rules for:

- in-combat resurrection limits;
- restored Health/resources;
- resurrection sickness/penalties;
- encounter restrictions

remain ability/content balance decisions.

### 36.2 Auras through death

Whether a particular long-duration aura persists through death should be explicitly authored or governed by a later global convention.

The aura architecture must be capable of distinguishing expiration/removal due to death from ordinary natural expiration where gameplay requires it.

---

## 37. Telegraphs and Readability

Combat should communicate dangerous actions clearly without requiring every mechanic to paint an exact geometric solution on the ground.

Telegraph channels may include:

- animation;
- cast bars;
- character facing;
- VFX buildup;
- ground indicators;
- audio;
- environment changes.

Precise ground telegraphs are appropriate where exact area boundaries are important.

Other attacks may rely on readable animation/facing/cast information.

The objective is for creatures to appear to perform attacks, not merely to draw coloured polygons that solve the mechanic for the player.

---

## 38. Collision and Combat Geometry

**Roster constraint (2026-12-10):** no knockback abilities. Voluntary movement and authored control are distinct; generic displacement references elsewhere in this PDD do not authorise knockback, and any other involuntary physical displacement requires explicit design approval.

Normal allied-player hard collision should not be required for combat.

Ordinary combat should not depend on players physically body-blocking one another.

World geometry, encounter objects and deliberately authored large-creature collision remain meaningful.

Temporary ability-created denial/collision objects may exist where specifically designed.

Front-line gameplay should primarily arise from:

- threat;
- positioning;
- facing;
- area denial;
- slows/control;
- interception/protection abilities;
- encounter geometry;

rather than universal hard player collision.

---

## 39. Combat UX Requirements

The combat UI must expose enough information for players to understand the state that affects their decisions.

At minimum this includes:

- selected target;
- target Health/resources as appropriate;
- cast/channel progress;
- important target auras;
- important self auras;
- remaining aura durations;
- aura stack counts;
- cooldown/GCD state;
- resource state;
- combat outcomes;
- interruptible cast information where appropriate.

### 39.1 Aura ownership

The player must be able to identify and track **their own authored aura contribution** on a target.

This is particularly important for:

- DoTs;
- HoTs;
- curses;
- class marks;
- debuffs that must be refreshed;
- talents that interact with the player's own aura.

The UI does not need to pretend another player's copy is the same runtime instance.

### 39.2 Combat log

Combat logging should retain:

- source;
- target;
- ability/aura source;
- amount;
- damage/healing type;
- miss/dodge/parry/block/resist outcomes;
- critical outcome;
- absorption;
- threat where surfaced by meters/debugging.

### 39.3 Threat UI

The UI may surface:

- current target threat;
- relative threat position;
- target-of-target;
- warnings when close to taking aggro.

Exact presentation belongs to UI/UX.

---

## 40. Class-System Interaction

This PDD provides the combat substrate for the class mechanics already identified elsewhere.

Examples include:

- Exemplar defensive and threat tools;
- Wayfarer deadzone/close-range/spatial interactions;
- Votary Consecrated Ground candidate;
- Sorcerer Instability and authored magical auras;
- Occultist pacts and authored curses/corruptions;
- Wildspeaker constructed totem/inscriptions;
- Mystic spiritual connections/echoes (candidate).

The Combat system should provide reusable primitives rather than hard-code these class identities into the core engine.

---

## 41. Multiplayer and Server Authority

The server is authoritative for combat outcomes.

This includes:

- cast legality;
- cooldown/GCD legality;
- resource costs;
- target validity;
- range;
- facing where required;
- line of sight;
- projectile impacts where gameplay-relevant;
- hit/miss;
- Dodge/Parry/Block;
- critical results;
- mitigation;
- absorption;
- Health/resource changes;
- aura application/ticking/removal;
- crowd control;
- threat;
- taunt;
- death;
- resurrection.

The client may provide immediate presentation/prediction but cannot authoritatively decide a combat result.

### 41.1 Latency tolerance

Server validation should include deliberate tolerances where required for:

- cast-end range;
- channel range;
- facing boundaries;
- movement cancellation;
- target position.

These tolerances must reduce false rejection without allowing obviously impossible attacks.

No core combat mechanic should require consistently sub-frame network reaction from the player.

### 41.2 Combat presentation and cosmetic networking

Combat VFX and SFX should normally be derived locally from gameplay state or events that the client already receives.

For example, when a replicated spell-cast, aura, hit or other authoritative combat event contains enough information to determine its authored presentation, the client should trigger the corresponding animation, VFX and SFX locally from the relevant definition rather than requiring a second dedicated network message for the same presentation.

Dedicated server-to-client cosmetic events remain valid for presentation that cannot be reconstructed from an existing replicated gameplay event. Examples include:

- a server-generated world-position effect;
- a server-selected transient effect or variant;
- a cosmetic event that exists independently of an ordinary spell/aura/combat-state message;
- another presentation event whose authoritative trigger or placement exists only on the server.

These dedicated cosmetic messages are presentation only. Receipt of a VFX/SFX message must never determine damage, healing, hit resolution, projectile collision, aura state, target state, actor position or another gameplay-authoritative outcome.

The existing dedicated networked VFX/SFX publication surfaces are therefore retained as reusable infrastructure. Ordinary spell VFX/SFX should migrate toward local derivation from replicated combat events when the production combat presentation path is implemented.

That migration is intentionally deferred from the current networking-foundation work and belongs to the later phase that builds out production combat presentation and spell execution.

---

## 42. Persistence

Normal active combat state is transient.

The following are **not** intended to persist through a server restart as an in-progress combat encounter by default:

- threat tables;
- active casts;
- auto-attack state;
- short combat auras;
- NPC combat target;
- temporary encounter mechanics.

Any aura containing an active defence or absorption effect, including a mixed-effect aura, must use RuntimeOnly (§§16, 18, 20): discard remaining charges and pools on target death, logout, world transfer, actor retirement or restart; ordinary streaming of an unchanged runtime actor is not retirement. Never serialize these per-component consumable values or reconstruct them from authored maxima on admission.

Other long-duration world buffs or special persistent aura-like effects may opt into persistence if another system explicitly requires it. Preserve existing allowed persistent aura forms: reconstruct derived Haste contributions from the restored instance's authored Haste components and accepted stacks using the existing spell modifier source, without replaying immediate On Apply effects or adding a persistence field for Haste.

Player Health/resource persistence belongs to the character/persistence design.

---

## 43. Content Authoring Requirements — Abilities

Ability authoring must support, as applicable:

### Identity

- name;
- icon;
- description/tooltip;
- tags.

### Timing

- instant/cast/channelled;
- cast time;
- channel tick timing;
- movement allowed while casting;
- cooldown;
- Haste scaling where appropriate;
- charges;
- GCD participation.

### Targeting and spatial rules

- target form;
- maximum range;
- optional minimum range/deadzone;
- target disposition;
- facing requirement;
- line-of-sight requirement;
- ground/directional geometry;
- movement/charge destination where applicable.

### Costs

- resource;
- amount;
- payment phase;
- interrupt refund behaviour.

### Effects

- reusable effect definitions;
- damage/healing scaling;
- attack type;
- damage school(s);
- weapon-damage contribution;
- threat coefficient;
- projectile behaviour;
- aura application;
- combat events.

---

## 44. Content Authoring Requirements — Auras

Aura authoring must support:

### Identity

- name;
- icon;
- description/generated tooltip;
- buff/debuff presentation;
- tags.

### Timing

- duration;
- tick interval;
- maximum stacks;
- stacking behaviour.

### Components

For each component:

- execution phase;
- target;
- reusable effect type;
- effect parameters.

### Triggered events

For each event:

- combat-event type;
- optional filters;
- chance where appropriate;
- target selection;
- one or more reusable effects.

### Removal

Where relevant:

- dispellability/removal category through explicit mechanics/tags;
- On Dispel behaviour;
- On Expire behaviour;
- persistence through death where explicitly required.

---

## 45. Technical Direction — Aura Architecture

The target architecture is conceptually:

    AuraDefinition
    ├─ Identity
    │  ├─ Name
    │  ├─ Icon
    │  ├─ Description
    │  └─ Tags
    ├─ Lifetime
    │  ├─ Duration
    │  ├─ Tick Interval
    │  ├─ Stack Behaviour
    │  └─ Max Stacks
    ├─ Components[]
    │  ├─ Phase
    │  ├─ Target
    │  └─ Reusable Effect
    └─ Events[]
       ├─ Combat Event
       ├─ Filters / Chance
       ├─ Target
       └─ Reusable Effects[]

Runtime instance state includes:

    AuraDefinition
    Caster
    Target
    Runtime Instance Identity
    Remaining Duration
    Stacks
    Per-stack timing where required
    Runtime effect state where required

The server owns this runtime state.

---

## 46. Existing Codebase — Foundations to Retain

The current implementation already provides several appropriate foundations.

### 46.1 SpellDefinition

Existing fields already support:

- cast time;
- cooldown;
- charges;
- Haste-scaled cooldown;
- GCD participation;
- range;
- channelling;
- movement while casting;
- resource costs;
- reusable components;
- tags.

These should be extended rather than replaced.

### 46.2 Spell components

The existing:

- SpellCastPhase;
- SpellEffectDefinition;
- SpellTargetDefinition;

composition model is compatible with this PDD.

### 46.3 Real-time aura timing

Current AuraDefinition already has:

- BaseDuration;
- BaseTickInterval;
- components;
- tags.

This is appropriate for the real-time RPE2-style aura architecture.

### 46.4 Server-authoritative managers

Existing server managers for:

- spellcasts;
- cooldowns;
- auto-attacks;
- auras;

provide a useful separation of responsibilities.

---

## 47. Existing Codebase — Required Changes

The following current implementation details conflict with or fall short of this PDD.

### 47.1 Aura condition modes

Remove the combat-aura concepts:

- Condition_Stack;
- Condition_Extend;
- ConditionStack.

Replace them with ordinary aura stacking semantics.

### 47.2 Incomplete aura stack implementation

Current ServerAuraManager.TryResolveStacking() only implements the condition-oriented enum branches while other declared modes fall through.

The aura manager must implement the final authored stacking model consistently.

### 47.3 Aura runtime ownership

The current aura implementation primarily finds existing auras by definition on the target.

It must instead preserve **definition + caster + target** runtime identity so multiple players can own independent copies correctly.

### 47.4 AuraBehaviour

Phase out the current bespoke AuraBehaviour pathway.

Equivalent behaviours should be represented through aura events and reusable effect handlers.

### 47.5 Aura event architecture

Add RPE2-style data-driven aura event handlers so an aura can react to combat events without a bespoke C# behaviour.

### 47.6 Aura event provenance

Periodic and triggered aura effects must emit combat events that carry their exact source aura/instance/caster.

This is required for future talent design.

### 47.7 Block

The current damage implementation treats Block as complete avoidance.

Implement flat active Block as defined by this PDD; remove the legacy Deflection statistic.

### 47.8 Generic spell resistance prototype

The existing spell_resistance / spell_expertise full-resist logic is inconsistent with the intended per-school resistance model and should not be treated as final.

### 47.9 Avoidance calculation

The current prototype selects an avoidance type and then performs a second roll against that selected chance.

Replace random avoidance selection with eligible guaranteed active defensive opportunities.

### 47.10 Threat

Current NPC threat simply adds raw incoming damage from player attackers.

It must be expanded to the authored coefficient/modifier/effective-damage model in this document, including:

- threat coefficient;
- Threat Generated modifier;
- healing threat;
- periodic threat;
- taunt override;
- deterministic targeting.

### 47.11 Minimum range and facing

Ability authoring/runtime needs explicit support for:

- minimum range/deadzone;
- facing constraints;
- corresponding server validation.

### 47.12 Line of sight

Line-of-sight requirements need an explicit ability/targeting contract and server validation path.

### 47.13 Projectile distinction

The current projectile implementation primarily delays a resolved hit to match projectile travel time.

The engine must distinguish that presentation model from genuinely physical/projectile-collision gameplay where an ability requests it.

### 47.14 Spell VFX/SFX network duplication

Current spell/effect paths may publish dedicated network VFX/SFX messages even when the same presentation can be derived from an authoritative combat event already delivered to the client.

Do not remove the dedicated network cosmetic APIs: they remain required for genuinely server-originated transient presentation such as server-generated world-position effects and other cosmetic events that cannot be reconstructed locally.

When production combat presentation is implemented, audit spell-driven VFX/SFX call sites and move deterministic spell presentation to local client reactions to the existing replicated spell/combat event wherever possible. This avoids duplicate network traffic without weakening server combat authority.

This migration is deferred to the later combat implementation phase and is not part of the current Stage 1.5 networking-foundation work.

---

## 48. Dependencies

This system directly depends on or constrains:

- [MMORPG Master PDD](../MMORPG-Master-PDD.md)
- [Class Design PDD](Class-Design-PDD.md)
- [Character Stats and Progression PDD](Character-Stats-and-Progression-PDD.md)
- [Items, Equipment and Loot PDD](Items-Equipment-and-Loot-PDD.md)
- [Abilities and Talents PDD](Abilities-and-Talents-PDD.md)
- [NPC and Creature Design PDD](NPC-and-Creature-Design-PDD.md)
- [AI and Encounter Behaviour PDD](AI-and-Encounter-Behaviour-PDD.md)
- [Dungeon and Group Content PDD](Dungeon-and-Group-Content-PDD.md)
- [Group and Raid Systems PDD](Group-and-Raid-Systems-PDD.md)
- [PvP PDD](PvP-PDD.md)
- [UI and UX PDD](UI-and-UX-PDD.md)
- [Movement and Traversal PDD](Movement-and-Traversal-PDD.md)
- [Account, Character and Persistence PDD](Account-Character-and-Persistence-PDD.md)

Where dependent documents remain placeholders, the combat rules explicitly locked here remain authoritative within this scope.

---

## 49. Open Design Decisions

The major combat architecture is considered designed.

The remaining open work is primarily tuning or dependent-system detail.

### 49.1 Numerical combat tuning

- exact miss/hit curves;
- exact critical curves;
- exact critical-damage/healing multipliers;
- calibration of opposed Attack/Defence curves (100% parity hit, 4% baseline crit, 40% soft ceiling fixed design targets);
- Haste relationships (flat percentage effects only); calibration of authored Injury generation/removal parameters and NPC caps (death clears Injury and no offline recovery); Cast Pressure caps and channel rules;
- exact GCD tuning if changed from the current 1.0-second baseline.

### 49.2 Facing

- exact frontal attack arc;
- tuning of the authored default/override defensive arcs (initial default 180 degrees).

### 49.3 Range

- standard melee interaction distance;
- default Bow/Crossbow deadzones where individual abilities use them;
- exact latency buffers.

### 49.4 Damage mitigation

- shared Resistance curve calibration;
- resistance curve;
- multi-school mitigation rule;
- balance validation of authored active opportunity durations, charge counts and frequency; verify fixed Block → Dodge → Parry selection and Resistance → Block → absorption magnitude order.

### 49.5 Crowd control

- standard duration conventions;
- boss/elite immunity conventions;
- PvP diminishing returns if PvP adopts them.

### 49.6 Auras

- final complete set of stacking modes beyond Refresh Duration / Independent Duration if genuinely required;
- whether any components ultimately require independent tick intervals;
- global conventions for aura persistence through death;
- exact dispel taxonomies if content requires broader categories than tags.

### 49.7 Threat

- exact default threat coefficients beyond the 1.0 damage / 0.5 healing baseline;
- threat UI thresholds;
- whether any encounters/classes require a target-switch threshold rather than immediate highest-threat selection.

### 49.8 Death/resurrection

- combat-resurrection limits;
- resurrection resource state;
- world respawn/corpse flow.

These are not blockers to the combat architecture defined here.

---

## 50. Validation Criteria

The Combat system can be considered correctly implemented when the following are true.

### 50.1 Core targeting

- Hard-target combat functions as the default.
- Ground, directional, area, charge/leap and placed-object abilities can be represented.
- Limited physical projectile/skillshot mechanics can coexist with hard-target abilities.
- Camera, movement direction and target selection are not unnecessarily locked together.

### 50.2 Movement and casting

- Each cast/channel can author whether movement is allowed.
- Moving interrupts only abilities that require stationary casting.
- Incoming attacks never extend casts; eligible attacks accumulate per-cast Pressure from authored base timings, resolving only the recipient class's penalty.
- Explicit interrupts stop interruptible casts.

### 50.3 Facing/range

- Facing can be validated for attacks and defensive reactions.
- Parry and Block are directional by default.
- Dodge is not facing-dependent by default.
- Melee weapon categories do not receive different baseline reach.
- Abilities can author minimum range/deadzones.
- Line-of-sight validation is available.

### 50.4 Cooldowns and auto-attacks

- GCD and individual cooldowns are separate.
- Abilities can opt out of triggering the GCD.
- Charges work where authored.
- Auto-attacks do not trigger the GCD.
- Auto-attacks wait rather than cancel when temporarily out of range.
- Auto-attacks resolve through the ordinary combat-effect pipeline. Weapon auto-attacks derive raw swing damage from applicable Power * base swing interval / 3, without an independent authored damage or DPS term.

### 50.5 Hit and damage

- Melee/Ranged/Spell compare the correct Attack against Defence; excess rating produces bounded critical benefits.
- Melee supports Dodge/Parry/Block.
- Ranged and Spell support Dodge/Block, not Parry; attack-family eligibility is independent of school mitigation.
- Select at most one eligible active opportunity per landed direct attack (Block → Dodge → Parry); zero-damage hits consume charges subject to Dodge preservation, periodic and Defended attacks do not.
- Active Block prevents flat damage; no separate Deflection or passive Block chance.
- All six Resistances share the same numerical scale and mitigation formula; Light and Shadow use the same Spirit Resistance.
- Absorption consumes school-restricted before universal pools, earliest expiry first; reports pre-absorb, absorbed, actual Health damage and separate overkill. Fully absorbed direct or periodic damage does not change Health.

### 50.6 Healing

- Healing Power governs magnitude; Injury Healing only removes Injury; Injury Recovery has no intrinsic source.
- Eligible healing criticals use authored rules, not itemised critical rating; Injury suppresses Health restoration but cannot prevent raw-heal-based removal at 100% Injury.
- Raw healing, Injury suppression, actual Health restored, overhealing and Injury removed are distinguishable; ordinary direct/periodic/self-healing follows §17.
- Injury persists in absolute Health units across combat exit, logout and transfer, with no offline recovery; death clears it before callbacks and resurrection begins at zero. Maximum Health changes clamp only to the new cap.
- Both intrinsic and explicit online Health Recovery are suppressed using pre-tick Injury; Injury Recovery then removes its independent flat amount while alive.

### 50.7 Auras

- Named authored auras are the sole normal representation of ongoing combat effects.
- No generic combat-condition layer is required.
- Each aura owns its own duration, tick interval, effects, stacks, tags and presentation.
- Aura runtime identity includes definition, caster and target.
- Multiple players can independently maintain the same aura definition on one target.
- Periodic aura effects are executed through reusable effect handlers.
- Aura events can execute reusable effects from combat events.
- Aura-produced combat events retain exact aura/source provenance.
- Condition_Stack, Condition_Extend and ConditionStack are absent from the final combat-aura architecture.
- Ordinary content does not require bespoke AuraBehaviour classes.

### 50.8 Group buffs and crowd control

- Party buffs retain named class identity.
- Crowd control is authored as named auras using reusable Control effects.
- Cleanse/dispel mechanics can remove exact auras or explicitly tagged groups.
- Group value can exist independently of personal DPS.

### 50.9 Threat

- Each hostile NPC maintains an independent threat table.
- Effective applied damage generates threat using an effect coefficient.
- Effective healing generates appropriate engagement threat.
- Threat Generated modifiers work.
- Taunt temporarily overrides threat targeting without destroying the underlying threat table.
- Normal threat does not decay during an active engagement.
- Reset/death clears appropriate NPC threat state.

### 50.10 Authority and feedback

- Server validation controls all combat outcomes.
- Latency buffers exist where necessary without making invalid attacks legal.
- Players can see their own aura durations/contributions, including remaining defensive charges and absorption capacity where applicable.
- Combat logs preserve source, target, aura/ability provenance and meaningful resolution results.

---

## 51. Design Summary

Ninth Age uses conventional, readable hard-target MMORPG combat as its foundation while allowing selected spatial mechanics to create richer positioning and encounter design.

The combat model deliberately avoids action-MMO assumptions:

- no universal dodge roll;
- no frame-perfect block/parry requirement;
- no damage-based cast pushback; class-specific Cast Pressure instead;
- no weapon-category melee-reach micro-management.

Instead, tactical depth comes from:

- facing;
- positioning;
- authored range/deadzones;
- ground/directional abilities;
- class-specific active defence;
- interrupts;
- named auras;
- class buffs;
- threat;
- reusable combat interactions.

The aura system follows the RPE2 philosophy:

> **individual authored aura identity, reusable hard-coded effect/event mechanics.**

This preserves class identity and enables precise talent interactions while preventing a proliferation of bespoke runtime code.

The remaining combat work is predominantly numerical balance, class-specific content and encounter-specific rules rather than unresolved core architecture.
