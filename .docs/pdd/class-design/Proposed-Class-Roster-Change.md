# Ninth Age — Proposed Class Roster Change

**Project:** Ninth Age  
**Document type:** Design brief / roster change proposal  
**Status:** PROPOSED — owner review required; not an implementation specification  
**Date:** 2026-12-10  
**Scope:** Eight-class roster, class identities, retained designs, proposed specialisations, gameplay boundaries and outstanding design decisions.

## 1. Purpose and authority

This brief records the outcome of the recent class-design discussion. It proposes replacing the current nine-class roster with eight more distinct classes, grounded in the history and cultural practices of Ninth Age rather than requiring direct equivalents to conventional MMORPG archetypes.

The [Class Design PDD](../Class-Design-PDD.md) and its individual class PDDs remain the authoritative design baseline until this proposal is explicitly approved and reconciled with them. No implementation, asset migration, changes to class IDs, balancing, or changes to established lore are authorised by this document.

**Decision labels:**

- **Discussion direction:** explicitly supported in the class discussion; still part of an unapproved roster proposal.
- **Candidate:** suggested specialisation, mechanic or role for further design, not an agreed implementation requirement.
- **Open:** requires owner decision or further design.
- **Retained:** existing PDD remains authoritative, except where an expressly identified proposed change would require reconciliation.

## 2. Proposed roster

| Proposed class | Current baseline | Identity | Specialisation direction |
|---|---|---|---|
| Fighter | Fighter | Martial mastery and battlefield discipline | Guardian, Battlemaster, Slayer (retained) |
| Agent | Duellist | Precision, deception and exploitation | Assassin, Fencer, Saboteur (candidates) |
| Wayfarer | Ranger | Pursuit, marksmanship and preparation | Marksman, Trapper, Stalker (candidates retained from Ranger) |
| Sorcerer | Sorcerer | Raw magical power and Instability | Cataclyst, Fluxweaver, Voidbrand (retained) |
| Votary | Cleric and Exemplar | Conviction, Light magic and sacred warfare | Restoration, Exemplar, Martyr (candidates) |
| Mystic | Spirit/Mind aspects of Cleric; replaces the separate Ascetic concept | Spirit, consciousness and spiritual connections | Spiritual restoration, psychic manipulation, projection (candidate disciplines; names TBD) |
| Occultist | Occultist | Pacts, curses and supernatural bindings | Pactbound, Binder, Hexer (candidates) |
| Wildspeaker | Naturalist | Growth, decay, weather and transformation | Specialisations TBD; Warden, Totemist and Primalist remain reference concepts |

The proposed roster has eight classes. Cleric, Exemplar and Ascetic cease to be independent playable classes under this proposal. Exemplar can remain an in-world vocation and a candidate Votary specialisation. Asceticism can remain a cultural or philosophical practice; there is no requirement to preserve an unarmed supernatural martial class or transfer its entire toolkit. Duellist, Ranger and Naturalist are replaced by broader identities rather than simply renamed without review.

## 3. Design principles

- A class is a coherent approach to combat and power, not necessarily a job title, religious office, social caste, school of magic or equipment category.
- Each class needs a distinctive, readable moment-to-moment combat loop and a shared early toolkit. Specialisations deepen or redirect that loop rather than existing as disconnected classes.
- Novelty must justify its action-bar, player-learning, content-authoring and balance cost. Do not invent complex systems solely to distinguish a class.
- Preserve the existing hard-target combat model, authored spatial abilities, facing, threat, interrupts, auras and progression contracts in the [Combat System PDD](../Combat-System-PDD.md) and [Abilities and Talents PDD](../Abilities-and-Talents-PDD.md). Do not require universal player collision, twitch defences or physical formation simulations.
- **Discussion direction: no knockback abilities.** The new roster must not depend on knockbacks or involuntary physical displacement for tactical control. This is a proposed cross-class constraint, not a retroactive edit to the current combat PDD. Existing displacement references in the Fighter and capability matrix need explicit reconciliation if approved. Voluntary movement (e.g. charges and existing Sorcerer rift travel), slows, roots, interrupts and other authored control are distinct; exact boundaries for other forced movement remain to be resolved.
- Group encounters should admit multiple viable compositions. No class-exclusive mandatory buff, control or mitigation mechanic should be required for ordinary group content. Every class should have a workable solo baseline.
- Existing level-10 specialisation, cross-tree talent, early ability budget, stat/equipment, Injury and Cast Pressure contracts remain unchanged unless separately approved. Candidate ability examples in this brief are not additions to the authored spell roster.

## 4. Fighter — retained

**Discussion direction:** retain Fighter and its established Guardian, Battlemaster and Slayer specialisations; abandon Armsman as a replacement class name.

**Fantasy:** mastery of weapons, armour, physical combat, tactical awareness and battlefield discipline. Fighter is the broad warrior archetype, separate from the Agent's opportunistic rogue-like combat.

**Mechanic:** retain the existing Momentum design direction, with the Momentum/Maneuver Points relationship still unresolved. Successful martial actions and tactical opportunities can enable stronger attacks, defence or control. Do not redefine the current resource contract here.

| Specialisation | Identity / role |
|---|---|
| Guardian | Tank; blocking, interception, mitigation, threat and holding ground. |
| Battlemaster | Melee damage/control; maneuvers, counters, armour penetration, tactical support and disruption. |
| Slayer | Melee damage; sustained aggression, bleeding and offensive Momentum. |

**Engagement control in NA:** use defensive facing, attack timing, disarms, movement restrictions, interrupts, threat, debuffs and ally protection. A Fighter may use voluntary movement to establish a useful position. Do not assume allied collision or force enemies apart with knockbacks. A frontline is an emergent consequence of threat, range, control and player decisions, not a physical wall.

**Open:** resource generation/spending/decay, weapon restrictions and shield dependence remain as specified in the [Fighter PDD](Fighter-PDD.md). Remove proposed knockback/physical displacement from candidate Fighter tools if the roster proposal is approved.

## 5. Agent — proposed

**Discussion direction:** Agent replaces Duellist; retain the distinct rogue-like niche, separate from Fighter. Specialisations require close attention.

**Fantasy:** trained in precision, deception, infiltration, espionage and exploitation of vulnerabilities. Arhîn noble-house rivalry, espionage, sabotage and assassination provide a strong cultural anchor without making the class exclusive to that culture.

**Candidate loop:** create or recognise an opening, exploit it through a precise attack or disruptive technique, then reposition or use a defensive/escape tool. The current Duellist Opportunity concept is a useful starting point. Energy and Combo Points are not automatically retained or removed.

| Candidate spec | Role / mechanical identity |
|---|---|
| Assassin | Melee damage; preparation, stealth-led openings, poisons, burst and finishing attacks. |
| Fencer | Melee damage; feints, parries, ripostes, counters and sustained precision. Should work openly without depending on stealth. |
| Saboteur | Melee damage/disruption; misdirection, disables, disorientation and deliberate exploitation of enemy vulnerabilities. |

**Boundaries:** Agent should exploit discrete openings rather than Fighter's sustained engagement control or Wayfarer's prey preparation. Ordinary stealth should principally establish an opening, unlike Voidbrand's recurring stealth-state loop. No assumption of permanently invisible combat or mandatory stealth rotations.

**Open:** exact resource, stealth access, poison model, Saboteur's sustainable damage/control mix, weapon allowances and specialisation differentiation. Shadowcraft remains reserved for the profession. See [Duellist PDD](Duellist-PDD.md).

## 6. Wayfarer — proposed

**Discussion direction:** replace Ranger with Wayfarer, broadening the fantasy to hunters, scouts, travellers and wilderness specialists.

**Fantasy:** primarily martial, controlling engagement distance and conditions using observation, knowledge of terrain and creatures, ranged weapons, tracking and preparation. Does not require nature magic.

**Candidate loop:** prepare and identify a Quarry, manage Focus and engagement range, exploit opportunities, then reassess or pursue when the prey changes. Retain the Ranger's Focus/Quarry concepts for refinement; Quarry should not be merely a generic damage debuff.

| Candidate spec | Role / mechanical identity |
|---|---|
| Marksman | Ranged damage; aimed attacks, precision and weak-point exploitation. |
| Trapper | Damage/control; traps, area denial and preparation. |
| Stalker | Mobile damage; pursuit, ambush and close-range skirmishing; exact melee/ranged mix open. |

**Boundaries:** Wayfarer uses knowledge of nature; Wildspeaker harnesses natural forces. Agent focuses on deception and opponent vulnerabilities, not hunting.

**Open:** companion eligibility (not compulsory or class-defining), Focus generation, Quarry selection and switching, Stalker weapon mix, trap utility against bosses and mobile targets. Preserve existing Ranger Cast Pressure direction unless explicitly revised. See [Ranger PDD](Ranger-PDD.md).

## 7. Sorcerer — retained in full

**Discussion direction:** revert to the established Sorcerer design in its entirety. Spellwright is rejected as a replacement; spell composition, modifier buttons and reactive/configured composition systems are not proposed.

**Fantasy:** directly manipulates raw primordial/elemental magic, straining the world's protective magical field. Its volatility is compatible with formal Arhîn magical education; knowledge does not make the forces being manipulated inherently stable.

**Established mechanic:** Mana + Instability, a Sorcerer-specific risk/reward system. Surge is not an additional resource. Preserve the existing spell, talent, progression, Cast Pressure and Instability specifications without simplification or redesign.

| Agreed spec | Role | Instability relationship | Initial spec spell |
|---|---|---|---|
| Cataclyst | Ranged spell DPS | High | Molten Barrage |
| Fluxweaver | Shield/indirect-healing healer | Moderate | Locus |
| Voidbrand | Melee spell DPS with recurring stealth-state play | Low | Phase Shift |

The shared level 1–10 toolkit (Chaos Bolt, Brand, Crystallise, Winds of Wisdom, Nullify, Dimensional Rift and Control Rift: Nova) and later talents remain as documented. In particular Fluxweaver is a full healer, not a generic sustained-damage caster, and Voidbrand is melee spell DPS rather than a generic ranged marks-and-detonation spec.

The [Sorcerer PDD](Sorcerer-PDD.md) is authoritative for the complete class design, existing implementation gaps and unresolved tuning; do not infer new changes from this brief.

## 8. Votary — proposed

**Discussion direction:** consolidate Cleric and Exemplar into one class. Votary is preferred because it describes devotion without restricting the character to a priestly office or a particular martial vocation. Retain Light-based healing and a heavy-armoured melee damage direction.

**Lore foundation:** Mahlist Light magic is the positive aspect of soul/spirit magic, manifested through conviction. It does not require active intervention from Mahlfach/Osmutuun. Established Eldani Exemplars may serve the Crown, militant Mahlist orders or independent orders. Different faiths can have different explanations, institutions and presentation. Extending Light magic to secular convictions or all religious traditions is not established lore.

**Candidate mechanic:** conviction, vows or commitments that reward consistent conduct, for example restoration, protection, sacrifice or responding to threats against allies. Consecrated Ground and existing Exemplar Vows are reference concepts, not automatically mandatory mechanics.

| Candidate spec | Role / mechanical identity |
|---|---|
| Restoration (name provisional) | Light healer; direct restoration, cleansing and preservation. |
| Exemplar | Heavy-armoured melee DPS; sacred weapons, martial Light and conviction expressed through combat. |
| Martyr | Protective support/healing candidate; barriers, sacrifice, intercession and damage redistribution. Tank/off-tank viability is open, not assumed. |

**Boundaries:** Votary manifests Light through conviction; Mystic works directly with spiritual connections and consciousness. Sacred warfare is an expression of the same discipline, not an independent base class.

**Open:** class-wide resource, vow behaviour, consequences of breaking commitments, equipment access, whether Martyr is a healer/support or tank, healing/absorption interactions with Injury, and handling existing Cleric/Exemplar Cast Pressure and toolkit provisions. See [Cleric PDD](Cleric-PDD.md) and [Exemplar PDD](Exemplar-PDD.md).

## 9. Mystic — proposed new identity

**Discussion direction:** Mystic replaces the working name Medium. Develop spirit-based healing and manipulation without requiring a monk, ascetic or unarmed combat fantasy.

**Lore foundation:** consciousness is central to the cosmology; Auris Koth's spirit was separated from his body and later bound into a ring. Arhîn runic scriptures induce trances and memory viewing. These establish narrative precedents, not a universal mortal capability to replicate divine feats.

**Fantasy:** study and manipulation of the relationship between the mind, spirit and physical body. The Mystic works with spiritual essence and connections rather than invoking Light through conviction or obtaining power through supernatural bargains.

**Candidate mechanic:** establish a limited set of spiritual connections with individuals, then channel restoration, protection or harmful effects through them. A healer could manage links to allies instead of relying exclusively on conventional direct-healing spells. An offensive Mystic might disrupt an enemy's consciousness or project spiritual manifestations. Avoid requiring continuous maintenance of numerous individual action-bar abilities or links.

Candidate disciplines (not final spec names or number):

- Spiritual restoration — healer; spiritual equilibrium, vitality transfer, protection and restoration through connections.
- Psychic manipulation — caster damage/control; perception, mental pressure and hostile spiritual connections.
- Spiritual projection/manifestation — distinct offensive or support direction, role and feasibility open.

**Open:** whether mortals can deliberately project spirits or transfer vitality; what spirits and consciousness are, how they relate to Light, whether psychic magic should partly or wholly belong to Occultist (earlier discussion suggested that allocation), resource/link limits, Cast Pressure, equipment, and a complete spec set. No resurrective, mind-control or divine-level powers are assumed. The separate Ascetic combat design is not retained by default; see [Ascetic PDD](Ascetic-PDD.md) and [Cleric PDD](Cleric-PDD.md) as references only.

## 10. Occultist — retained name, refined identity

**Discussion direction:** retain Occultist rather than renaming the whole class Binder. Binding is a technique within a wider esoteric discipline.

**Fantasy:** harnesses hidden supernatural forces by bargaining, binding, cursing and exploiting external relationships. Pacts should be one important expression of occult practice, not a requirement that every effect be bestowed by an entity. Fey worship alone does not make someone an Occultist; recognised Arhîn priesthoods and suspect cults are distinct social phenomena. Forbidden status varies by culture.

**Candidate mechanic:** conditional supernatural relationships: power in exchange for obligations, costs or risks; controlling a bound entity or maintaining a curse may change the available tactical choices. Keep the class loop readable, rather than designing a separate contract system per spell.

| Candidate spec | Role / mechanical identity |
|---|---|
| Pactbound | Caster damage; negotiated access to external power and obligations. |
| Binder | Summoning/control-oriented damage; restraining, binding and commanding entities or powers. |
| Hexer | Caster damage/control; curses, corruption and esoteric ritual effects. Candidate replacement for Oathbreaker; not final. |

**Boundaries:** Sorcerer directly manipulates magic; Mystic manipulates spirits and consciousness themselves; Occultist works primarily through esoteric bindings, bargains and conditional supernatural effects. The precise division of psychic and curse-related spiritual effects requires approval.

**Open:** whether pacts remain a shared class mechanic, patron choices, obligation consequences, summon limits, curse mechanics, Oathbreaker's future, and existing Cast Pressure/resource provisions. See [Occultist PDD](Occultist-PDD.md).

## 11. Wildspeaker — proposed

**Discussion direction:** Wildspeaker replaces Naturalist. Preserve the druid/shaman fantasy including weather magic; weather is not to be removed or reassigned.

**Lore foundation:** established Arhîn and Eldani naturalist traditions differ culturally. Arhîn druidic practice unintentionally deepens attunement to darker Aurësén ancestry; Eldani practice does not cause this. Othruum is associated with druidism, but ordinary fey worship and druidism are not synonymous. No specific ancestral powers, uniform religion or playable Cehîn eligibility follow from these facts.

**Fantasy:** channels interconnected natural systems, rather than merely casting spells associated with a woodland aesthetic.

**Candidate mechanic:** retain Attunement as a direction for refinement, potentially Growth–Decay with a Storm state. Do not introduce multiple separate resource bars solely to cover every domain.

| Candidate discipline | Domain |
|---|---|
| Growth | Restoration, regeneration, plant life and natural protection. |
| Decay | Decomposition, disease, consumption and natural cycles. |
| Tempest | Wind, rain, lightning and storms. |
| Primal | Animals, physical transformation and natural resilience. |

These are domains, not a four-specialisation decision. Growth and Decay may be complementary aspects of one discipline. Existing Warden (tank/support), Totemist (area/ritual support/healing) and Primalist (transformation/damage) concepts are reference options, not confirmed names. The final structure must give weather a meaningful gameplay home.

**Boundaries:** distinguish knowledge of nature (Wayfarer) from supernatural interaction with natural processes (Wildspeaker). Distinguish natural transformation and cycles from Mystic's direct soul manipulation and Occultist's external pacts. Weather spells are not a Sorcerer-only domain and do not automatically cause Instability.

**Open:** final specialisations, role eligibility, Attunement structure, transformation and totem access, weather placement, companions, Cast Pressure and racial/cultural presentation. See [Naturalist PDD](Naturalist-PDD.md).

## 12. Provisional role coverage

| Class | Tank | Healer | Melee DPS | Ranged/caster DPS |
|---|---|---|---|---|
| Fighter | Guardian | — | Battlemaster, Slayer | — |
| Agent | — | — | Candidate specs | — |
| Wayfarer | — | — | Stalker (candidate) | Marksman, Trapper (candidate) |
| Sorcerer | — | Fluxweaver | Voidbrand | Cataclyst |
| Votary | Open (Martyr) | Restoration; Martyr candidate | Exemplar | — |
| Mystic | — | Spiritual restoration candidate | — | Psychic/projection candidate |
| Occultist | — | — | — | Candidate specs |
| Wildspeaker | Candidate (Warden reference) | Candidate (Totemist reference) | Candidate (Primal) | Candidate (Tempest/nature) |

This is a discussion-level role map, not a capability matrix or matchmaking contract. Exact tank, healer, damage and support eligibility remains open except where retained by the existing design. In particular, if Martyr is not a tank, Wildspeaker tank viability and diverse tank options need careful review; no replacement Ascetic tank is assumed.

## 13. Review and adoption

Before treating this proposal as authoritative:

1. Approve the roster and class identities.
2. Resolve Votary/Mystic/Occultist magical boundaries, including psychic magic, and distinguish established world truth from player-facing beliefs. Do not expose hidden narrative truths as class selection knowledge.
3. Establish each revised class's shared combat loop, spec roles, resource model and early toolkit within the existing ability budget; keep Fighter and Sorcerer intact subject to the explicit no-knockback decision for Fighter.
4. Review the class capability matrix and cross-class control/defence/support coverage, role diversity and solo/party/raid/PvP viability. Reconcile no-knockback with existing authored capability proposals.
5. Update the parent Class Design PDD, affected class sub-PDDs and dependent design documents only after approval, preserving established Sorcerer decisions. Specify any code/data/character persistence migrations separately; do not assume renaming a display name requires changing persistent IDs.

No class definition assets, C# source, spell/talent data, existing PDDs or project workflow files are changed by this proposal.

## 14. Reference basis

Current dev-branch references: [Class Design](../Class-Design-PDD.md), [Combat System](../Combat-System-PDD.md), [Abilities and Talents](../Abilities-and-Talents-PDD.md), [Dungeon and Group Content](../Dungeon-and-Group-Content-PDD.md), [Character Stats and Progression](../Character-Stats-and-Progression-PDD.md), and the class-specific PDDs linked above.

Lore anchors are drawn from the previously reviewed [World Lore and History](https://github.com/FrontierDev/ninthage/blob/00526bd85421b75d753b48c34d1d5c7ca29b9bbc/.docs/Plans/World-Lore-and-History-PDD.md), [Eldani culture](https://github.com/FrontierDev/ninthage/blob/00526bd85421b75d753b48c34d1d5c7ca29b9bbc/.docs/Plans/Cultures/Eldani-Culture-PDD.md) and [Arhîn culture](https://github.com/FrontierDev/ninthage/blob/00526bd85421b75d753b48c34d1d5c7ca29b9bbc/.docs/Plans/Cultures/Arhin-Culture-PDD.md) records (pinned historical revision; lore files are not present in the current dev PDD directory). Proposed mortal magical capabilities, spec names and gameplay examples do not constitute additions to lore.
