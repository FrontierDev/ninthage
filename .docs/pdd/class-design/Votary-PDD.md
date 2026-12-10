# Ninth Age — Votary Class Design PDD

**Status:** Approved roster direction / preliminary toolkit — not an implementation specification  
**Project:** Ninth Age  
**Last updated:** 2026-12-10  
**Scope:** Light magic, conviction, sacred combat and tank/healer/DPS specialisations

### Shared stat and equipment contract

Use the [Character Stats and Progression PDD](../Character-Stats-and-Progression-PDD.md), [Combat System PDD](../Combat-System-PDD.md) and [Items, Equipment and Loot PDD](../Items-Equipment-and-Loot-PDD.md) for the direct Attack/Power, Defence, Resistance and Recovery catalogue and the Common/Uncommon/Rare equipment allowances. Class identity is expressed through authored base ability magnitudes, resource progression, talents, opportunity frequency and conversion efficiency rather than separate itemised hit/crit/haste ratings or passive avoidance. If this class uses Mana, ordinary substantive spells target 8–10% intrinsic Mana and the reference level-70 Mana split is 60% intrinsic/40% equipment. Intrinsic Recovery is class-authored by combat state; Injury Recovery has no intrinsic source. Active Dodge/Parry/Block use guaranteed eligible opportunities, not passive avoidance chances. Crit-specialised builds should not normally attain ~20% crit against contemporary targets until acquiring level-70 gear; exact conversion factors and rotation sustainability remain tuning. Existing class-specific mechanics and Cast Pressure rules remain distinct.

---

## 1. Authority and design status

Subordinate to the [Class Design PDD](../Class-Design-PDD.md), [Abilities and Talents PDD](../Abilities-and-Talents-PDD.md) and [Combat System PDD](../Combat-System-PDD.md). Three specs, shared early toolkit, level-10 active spec and cross-tree talents remain established. This document approves roster identity and intended roles, not a final spell catalogue or numerical balance.

## 2. Identity and lore

Votary consolidates the former Cleric's Light practice and former sacred Exemplar's supernatural abilities. Light is the positive aspect of soul/spirit magic, manifested through conviction; Mahlist power does not require active intervention from Osmutuun. Different religious institutions and teachings may interpret this differently. Do not infer universal secular conviction magic or rewrite cultural titles. Practical nonmagical martial protection belongs to the new Exemplar class.

## 3. Mechanic and shared toolkit

Conviction and Vows are the preferred shared direction; Consecrated Ground remains a candidate. Commitments should carry meaningful benefits and behavioural expectations, not trivial unconditional buffs. Exact resource, vow count, switching, and consecration interactions are open.

Retain the previous Cleric's **Interventions** (manual 5-second reaction windows) and **Sermon** teaching model as established historical design inputs for adaptation, not automatically a second and third class mechanic. Reconcile them with conviction and a viable shared melee/caster toolkit before authoring. Sermons were learned permanently by visiting Temples (Masked Saint in Eldanon, Tiandre in Suntower), without requiring allegiance; one selected teaching changes one group-buff spell. Divine Intervention previously opened a manual instant heal opportunity when an ally fell below 50% health. Do not silently discard or automatically carry forward the old shared Spirit/Psychic spells.

Shared candidates: Light damage, weapon-based sacred damage, restoration, protection, utility and a conviction interaction. Keep within existing early ability budget. At level 10 grant one active-spec defining ability; full tank/healer packages must be viable when group roles are required.

## 4. Specialisations

| Specialisation | Intended role | Design |
|---|---|---|
| Cleric | Healer | Direct and group Light healing, cleansing and preservation. |
| Templar | Melee DPS | Heavy-armoured sacred warfare, judgement, weapon attacks. |
| Martyr | Tank | Sacrifice, spiritual fortitude, absorption, intercession and damage redistribution; reliable threat, active mitigation and survivability as a dedicated tank, not a healing/support hybrid. |

## 5. Retained design material and open spell allocation

The former Cleric's approved Light spells are reference candidates for reassignment: Wrath (level 1, Light damage), Healing Light (level 4, direct heal), Sermon (level 6), Divine Intervention (level 10 shared), Ray of Hope (old Holy level-10 exclusive, long-cast single-target heal), Radiant Light (group heal first milestone) and Purification (channelled heal and cleanse capstone). Original levels and exclusivity are historical, not automatically approved for Votary. Preserve the underlying decisions pending the new toolkit pass. The former sacred Exemplar's Templar and Martyr themes, Vows and Consecrated Ground are relevant; Crusader is not a separate spec. See [historical Cleric PDD](https://github.com/FrontierDev/ninthage/blob/2e579b834b05a05d51b1fd7ba3dc6ccf56ecc803/.docs/pdd/class-design/Cleric-PDD.md) and [historical Exemplar PDD](https://github.com/FrontierDev/ninthage/blob/2e579b834b05a05d51b1fd7ba3dc6ccf56ecc803/.docs/pdd/class-design/Exemplar-PDD.md) for full previous spell contracts and unresolved parameters.

## 6. Cast Pressure, schools and equipment

Retain former Cleric reduced raw damage/healing magnitude at resolution for eligible casts, including the Injury interaction; exact application across martial/tank specs needs review. Light is the core magical identity; Physical remains distinct. Heavy armour and melee weapons for Templar, protective equipment for Martyr and healer-appropriate equipment for Cleric are directions, not locked proficiencies. No knockback abilities.

## 7. Further consideration and acceptance

Resolve conviction/Vows/Interventions/Sermon integration, shared spell allocation, Martyr's threat and sacrifice safety, armour and weapon access, injury/shield interplay, and final talents. Cleric must heal without rare triggers; Martyr must tank ordinary mobile encounters independently of specific allies; Templar must provide sustainable DPS. No mandatory Votary slot. Review capability matrix before detailed authoring.
