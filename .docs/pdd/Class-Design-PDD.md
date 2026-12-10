# Product Design Document: Playable Class Design

**Project:** Ninth Age  
**Document type:** Product Design Document  
**Status:** Active roster baseline; toolkit and numerical design remain provisional  
**Last updated:** 2026-12-10

# 1. Purpose

Eight classes and 24 specialisations. Preserve class-first progression, distinct combat loops and meaningful shared toolkits; no arbitrary runtime spell composition or independent weapon skill trees. This PDD defines the agreed roster and design direction, not an implementation specification. Individual class PDDs govern further detail. Existing runtime definitions and stable IDs require separately planned migration.

# 2. Current class roster

| Class | Specialisations | Intended roles | Class mechanic direction |
|---|---|---|---|
| Exemplar | Guardian / Battlemaster / Slayer | Tank / melee DPS / melee DPS | Momentum only |
| Agent | Assassin / Fencer / Saboteur | Melee DPS / melee DPS / DPS-disruption | Vulnerability exploitation; resource open |
| Wayfarer | Marksman / Trapper / Stalker | Ranged DPS / DPS-control / mobile DPS | Focus and Quarry |
| Sorcerer | Cataclyst / Fluxweaver / Voidbrand | Ranged DPS / healer / melee spell DPS | Mana + Instability |
| Votary | Cleric / Templar / Martyr | Healer / melee DPS / tank | Conviction and Vows candidate |
| Mystic | Spirit / Mind / Manifestation | Healer / DPS-control / open | Spiritual connections/echoes candidates |
| Occultist | Hexwright / Pactbound / Binder | DPS-control / DPS / DPS-control | Shared mechanic open; Essence candidate |
| Wildspeaker | Warden / Totemist / Primalist | Tank / healer / DPS | Construct and inscribe totem |

Mystic specialisation names and Manifestation role remain provisional. All other listed roster names and intended primary roles are approved directions. Existing Sorcerer specification remains in force. The former nine-class roster is superseded: Fighter → Exemplar; Duellist → Agent; Ranger → Wayfarer; former sacred Exemplar and Cleric → Votary with nonmagical protection transferred to the new Exemplar and spiritual/psychic material to Mystic; Ascetic → Mystic; Naturalist → Wildspeaker. Occultist retained with revised specs. Historical names are not runtime ID migration instructions.

# 3. Class design principles

Class is the primary gameplay identity, with shared abilities before specialisation. Three specialisations per class, active spec at level 10, all three talent trees open for investment. Preserve the existing hard-target combat model, class-specific Cast Pressure, equipment/weapon skill architecture and stat budgets. **No knockback abilities across the roster.** Voluntary movement, slows, roots, interruptions and other authored control remain distinct; do not infer a new forced-displacement mechanic. Weapons and armour remain proficiency-based with exact revised spec access open. No universal equipment eligibility or independent weapon ability lines are approved. Preserve cultural distinctions: faith, faction, caste, institution and class are not interchangeable. No hidden cosmological truth is automatically player knowledge.

# 4. Exemplar

Martial excellence; former Fighter renamed. Nonmagical martial/protective aspects of the former sacred Exemplar may be incorporated. Momentum is the only class-specific resource; no Maneuver Points. Guardian tanks through physical defence and protection; Battlemaster exploits tactics; Slayer sustains pressure. No knockback, sacred magic or compulsory religious affiliation. The historical Eldani religious title is distinct. Exact resource timing and equipment remain open.

See the [Exemplar PDD](class-design/Exemplar-PDD.md).

# 5. Agent

Former Duellist. Rogue-like precision, deception and opportunism. Assassin specialises in planned openings, poisons and executions; Fencer in counters, feints and ripostes; Saboteur in disruption and vulnerability creation. Stealth is not mandatory across all specs. Energy/Combo Points versus an Opportunity model remain open. Shadowcraft remains a profession name.

See the [Agent PDD](class-design/Agent-PDD.md).

# 6. Wayfarer

Former Ranger. Primarily martial knowledge of nature, pursuit, range and preparation. Marksman, Trapper and Stalker retain their identities. Focus and Quarry remain the mechanic direction. Companion access and weapon mix are open.

See the [Wayfarer PDD](class-design/Wayfarer-PDD.md).

# 7. Votary

Consolidates the old Cleric's Light and the old sacred Exemplar's supernatural abilities. Conviction manifests Light without requiring direct divine intervention. Cleric heals; Templar is heavy-armoured melee DPS; Martyr is a dedicated tank based on sacrifice, spiritual fortitude, absorption and protection. Vows and Consecrated Ground are candidates; former Sermon and Intervention design requires deliberate integration. See the dedicated PDD for legacy spell references.

See the [Votary PDD](class-design/Votary-PDD.md).

# 8. Mystic

Replaces Ascetic, not a renamed monk. Spiritual healing, consciousness and projection; Spirit (healer), Mind (DPS/control) and Manifestation (role open) are working names. Spiritual connections and echoes are mechanic candidates. Prior Cleric Spirit/Mind spell designs are retained as reference material requiring new authoring decisions; no inherited Flow or martial toolkit.

See the [Mystic PDD](class-design/Mystic-PDD.md).

# 9. Sorcerer

## 9.1 Identity and class mechanic

Sorcerers manipulate raw, volatile magic, putting strain on the world's protective field. Instability is a **Sorcerer-only** risk/reward mechanic, not a universal penalty for elemental spellcasting. Mana and Instability are the intended resources. **Surge no longer exists as a secondary resource**; it is the name of a later Cataclyst talent spell.

The shared toolkit is taught during levels 1–10, introducing ranged magical offence, a weapon-scaled melee spell, a small barrier that reduces Instability, party utility, a standard interrupt and dimensional rift controls. At level 10 the Sorcerer selects an active specialisation and automatically receives its defining first ability. Full specification and unresolved numerical decisions: [Sorcerer Class PDD](class-design/Sorcerer-PDD.md).

## 9.2 Agreed specialisation roles and Instability relationships

| Specialisation | Role | Instability philosophy | Initial level-10 specialisation spell |
|---|---|---|---|
| **Cataclyst** | **Ranged spell DPS** | Favour **high** Instability; exploit and continually generate it, later surviving extreme output. | **Molten Barrage** — channeled Fire damage; requires 40+ Instability, rapidly generates further Instability, no cooldown. |
| **Fluxweaver** | **Shield/indirect-healing healer** | Aim for **moderate** Instability as a reserve; generated Instability heals through marked allies; shields and later Rewind reduce/spend it. | **Locus** — one allied marker, healing proportionally to actual Instability gained. |
| **Voidbrand** | **Melee spell DPS / recurring stealth** | Prefer **low** Instability; melee attacks generate it and excess blocks re-entry into magical invisibility. | **Phase Shift** — magical invisibility sustained outside combat; combat re-entry depends on Instability. |

Voidbrand stealth is not Agent stealth: Agent uses stealth mainly as an opener, whereas Voidbrand repeatedly enters invisibility or stealth-qualified states as part of prolonged combat.

## 9.3 Confirmed level 1–10 shared spells

| Level | Spell | Function |
|---|---|---|
| **1** | **Chaos Bolt** | Ranged Chaos damage, generates Instability (Cataclyst-themed). |
| **2** | **Brand** | Weapon-scaled melee Chaos damage, -damage magnitude debuff (applicable damage family TBD) for 6 sec, generates Instability; 6-sec cooldown (Voidbrand-themed). |
| **4** | **Crystallise** | 1-sec cast, 6-sec cooldown; costs Mana, reduces Instability, small shield (Fluxweaver-themed). Fluxweaver talents can accelerate the cast and improve absorption. |
| **6** | **Winds of Wisdom** | Party Intelligence buff (utility). |
| **8** | **Nullify** | Moderate-range interrupt, 15-sec cooldown, Voidbrand-themed. Fifteen seconds is the standard interrupt cooldown. |
| **10** | **Dimensional Rift** | Creates one active rift maximum for that Sorcerer. |
| **10** | **Control Rift: Nova** | Destroys the active rift to deal area damage. |

These spells belong to the **base class** even when associated with a particular tree. Together with the initial level-10 spec ability, the character has seven combat abilities and one utility (excluding passives/ranks) before talent investment.

## 9.4 Advanced talent spells and culmination

| Tree | Talent spells | Progression of the combat loop |
|---|---|---|
| **Cataclyst** | **Pyroclasm** (long-cast heavy damage, high Instability generation); **Surge** (requires 80+ Instability, powerful damage, resets Instability to zero, grants **5 sec Overload**). | Gain damage from high Instability; finally push limits and survive a **forced low-Instability Overload phase**. During Overload take periodic self-damage and **cannot generate Instability**. |
| **Fluxweaver** | **Dissipate** (channel Instability reduction and minor pulses healing allies); **Rewind** (restore damage suffered in previous **4 sec**, by drawing down Instability). | Master Instability-backed shields and group healing; ultimately reverse recent **health damage**, not statuses or full world state. |
| **Voidbrand** | **Control Rift: Riftwalk** (teleport to active rift); **Superposition** (for **5 sec**, count as stealthed for **stealth-only abilities** but remain **visible/targetable**). | Extradimensional repositioning and strikes; culminate in more freely interleaved stealth-state combat. |

The final talent(s) of a tree should **meaningfully alter the rotation**, not simply be a larger spell. Exact talent placement/capstones remain open. Spell ranks can continue through level 70 independent of tree culmination.

## 9.5 Outstanding design and implementation gaps

The existing prototype still has a separate Surge stat and an older **Riftwalker** specialisation entry; neither reflects the agreed target design. The authoritative Sorcerer PDD details the migration work and unresolved numerical values.

Still to define: spell-specific Instability costs/gains, generation at cap, self-damage tuning, Phase Shift threshold, Rewind Instability expenditure and damage-history rules, rift lifetime/Riftwalk consumption, school assignment of other effects, mana costs, cooldowns and talent tier depth. Design high-damage spell scaling against ordinary NPCs so that early long-cast opening nukes do not trivialise encounters.

---

# 10. Occultist

Hexwright uses esoteric knowledge and curses; Pactbound honours voluntary agreements with more powerful entities; Binder forcibly binds lesser entities and extracts their power. Oathbreaker removed. Pacts are specific to Pactbound, and Essence is a shared resource candidate, not approved. Binder is not inherently a permanent pet spec.

See the [Occultist PDD](class-design/Occultist-PDD.md).

# 11. Wildspeaker

Former Naturalist. Preserve growth, decay, weather and transformation. Warden tanks; Totemist heals; Primalist deals damage. Construct an initially uninscribed totem and apply runes through ordinary abilities. Use authored effects and limited construct state; avoid predefined totem spam or arbitrary composition. Attunement is superseded as the primary concept; any remnant is open.

See the [Wildspeaker PDD](class-design/Wildspeaker-PDD.md).

# 12. Role coverage

Three intended tanks (Guardian, Martyr, Warden), four intended healers (Fluxweaver, Cleric, Spirit, Totemist), and multiple distinct melee/ranged damage paths. Manifestation role remains open. Test every tank/healer's complete toolkit and multiple feasible party compositions; no mandatory named class.

# 13. Cross-class Cast Pressure and proficiency

| Class | Consequence at resolution |
|---|---|
| Sorcerer | Miscast probability |
| Votary | Reduced healing/damage output on eligible casts (former Cleric direction; spec application open) |
| Occultist | Increased resource cost |
| Wildspeaker | Reduced healing/damage output (provisional) |
| Wayfarer | Additional miss chance |
| Exemplar, Agent | None |
| Mystic | Open; do not assume exemption or former Cleric consequence |

Class/specialisation/talent modifiers may change Pressure conversion and the diminishing conversion of surplus Attack into critical chance. Critical strikes by players generate Injury; crit-specialised classes can exert greater sustained healing pressure, subject to target-wide Injury diminishing returns and NPC caps. Defence is useful across all PvP roles. Injury Healing removes Injury; healing magnitude remains separate. Haste is a flat percentage ability/aura/talent modifier, never an equipment stat. Baseline crit is 4%, with a 40% soft ceiling; class conversion factors and Pressure caps remain tunable. Standard endgame crit is ~10%; specialists reach 20–30% with level-70 equipment, not during ordinary levelling. Mana-using classes target 60% intrinsic/40% equipment at 70, standard casts 8–10% intrinsic Mana; class-specific intrinsic Health/Mana Recovery has separate combat/rest rates (reference 0.25%/0.75% per second). No intrinsic Injury Recovery. Use guaranteed active defensive opportunities rather than passive avoidance or shield Deflection. Use direct item stats and authored ability base magnitude; legacy primary attributes are not routine item stats. Existing class-specific systems such as Instability remain distinct.

# 14. Outstanding design work

Define Mystic toolkit, shared mechanic and Manifestation role; formalise Wildspeaker construct lifecycle/inscriptions; resolve Occultist shared resource; develop Votary conviction and Martyr tank kit; resolve Agent vulnerability mechanics and Wayfarer Quarry; tune Exemplar Momentum; retain Sorcerer tuning and migration gaps. Reconcile prior Cleric spell roster (see Votary and Mystic), capability matrix, equipment rules and all runtime class/spec IDs before implementation. No automatic transfer of old class spell lists or assets.

# 15. Implementation constraint

Each class requires its own PDD defining resource generation/spending, ability categories, defence, mobility/control, equipment, role, progression, talents, multiplayer interactions, UI, animation and server-authoritative state before detailed implementation. Existing spell/talent definitions, assets and code are not changed by the roster decision. For design provenance see [roster decision record](class-design/Proposed-Class-Roster-Change.md).

# 16. Resource philosophy and shared costs

Use only resources that materially change play. Momentum is the only Exemplar-specific currency. Mana + Instability remains the Sorcerer contract. Focus and Quarry remain Wayfarer directions; Quarry is a target relationship, not necessarily a resource. Agent's resource, Votary's conviction model, Mystic's connections/echoes and Occultist's candidate Essence remain open. Wildspeaker's inscriptions represent construct state rather than a mandatory additional Attunement meter. Conventional Mana, Stamina, Energy and health-sacrifice costs remain class-specific decisions; do not introduce new resources merely for roster symmetry.

# 17. Weapon and armour direction

The [Items, Equipment and Loot PDD](Items-Equipment-and-Loot-PDD.md) and [Character Stats and Progression PDD](Character-Stats-and-Progression-PDD.md) own item budgets, proficiency requirements and weapon skill progression. Review Exemplar weapon flexibility, Agent weapon/stealth requirements, Wayfarer melee/ranged capability, Votary sacred melee versus caster and tank equipment, Mystic implements, Occultist equipment and Wildspeaker transformation. Light/Medium/Heavy armour remains the existing three-weight system. Equipment directions are not fixed class or spec permissions; neither universal access nor new weapon-specific skill trees were adopted. Establish role-appropriate equipment access and stat budgets before full ability authoring.

# 18. Design confidence and provenance

The eight-class roster, three specialisations per class, intended roles (except Mystic Manifestation), Momentum-only Exemplar, Occultist power relationships, no knockback and the Wildspeaker inscription direction are adopted. Most specific abilities, resource rules, weapon and armour permissions, school access and numerical balance remain provisional. Sorcerer's prior agreed toolkit and role specification remain intact. Historical class names, former Cleric spell decisions and previously proposed concepts remain available through the decision record and pinned source references; they do not represent current runtime entitlement. 

# 19. Ability-Toolkit Design Principles (2026-10-14)

The following principles are established design direction for all eight classes; exact ability lists and numerical balance are not yet approved.

1. **Class first.** Develop a coherent shared class toolkit before defining specialisation-specific abilities. The class itself must feel complete, not like three disconnected mini-classes.
2. **Accessible early combat with meaningful decisions.** The opening levels establish the core class loop, fundamentals of resource use and a few offensive, defensive and situational choices. Simplicity must not mean repeated use of one button; complexity is introduced incrementally.
3. **Specialisation depth later.** Active specialisation is selected at level 10 (per the Abilities and Talents PDD), but major exclusive spells and talent-driven gameplay transformations should generally arrive at mid-to-late levels. Early exceptions must be justified by role viability.
4. **Multiple paths to mechanical depth.** Talents can modify shared abilities, add passive interactions, or grant genuinely new active abilities. The base toolkit stays useful; specialisation makes it behave differently.
5. **Purpose, interaction and progression.** Plan each ability as a role in the toolkit: baseline attack, burst, defence, interruption, control, utility, etc. Avoid duplicate functions without a progression reason. Some early abilities may intentionally be superseded or become redundant (e.g., an early basic heal replaced by a later stronger one). Do not artificially preserve every ability at endgame.
6. **Complete but unequal toolkits.** Every class should have sufficient offense, survivability, and relevant situation/group contribution to play independently. Every class does **not** need every healing, movement, crowd-control or support mechanic. Role-specialised builds need all necessary tools for the role they claim to fulfil, but a healer need not use direct healing: for example, Sorcerer Fluxweaver specialises in shielding and Instability-proportional healing.
7. **Functional redundancy without forced composition.** Encounters may require tanking, healing, interrupts, control or counterplay; multiple class/specialisation combinations must reasonably provide required functions. No unique class mechanic, buff, dispel or summon should create a mandatory class slot in ordinary group content. Overlapping functional coverage need not mean identical ability buttons or effectiveness.
8. **Distinguish access from effectiveness.** Capability access, reliability, conditions, cooldown, range, resource cost and niche value are separate design decisions. Share functions selectively but retain different class solutions and strengths.
9. **Design in order:** (a) shared class + specialisation ability toolkit and interactions, (b) magical school(s) / Physical as appropriate, (c) ability names, icons, animation, visual effects and audio effects. Neither school themes nor presentation should determine the initial mechanical toolkit. **Once authored, every spell icon must conform to the [Radiant Slate Spell Icon Art Direction PDD](Spell-Icon-Art-Direction-PDD.md): a legible, distinctive, fully opaque, edge-to-edge painted square without baked UI frames or transparent backgrounds.**
10. **Level-10 playable identity:** use roughly **5–7 learned combat abilities (including learnable combat passives) plus 1–2 learned utilities (including utility passives)** through level 10 as a flexible budget, excluding ranks and inherent class mechanics. Before choosing a specialisation, the base class must be mechanically enjoyable. Selecting an active specialisation at **level 10** grants an immediate identity-defining spell without talent investment. Balance cumulative trainer costs across classes so more passives or skills do not unfairly penalise early gold expenditure.
11. **No early pull-deleting abilities:** lengthy cast / high-burst spells are principally mid-to-late progression tools. Balance against normal NPC health, not solely bosses. Establish meaningful gameplay decisions before introducing overwhelming opening attacks.
12. **Talent mastery without artificial ten-level milestones:** talent trees build from their level-10 introduction toward advanced mastery and a **rotation-transforming culmination**, rather than simply granting a high-number nuke at the end. Fundamental role viability must precede the capstone; spell ranks continue through level 70.

The [Abilities and Talents PDD](Abilities-and-Talents-PDD.md) remains authoritative for how class abilities, automatic active-specialisation abilities and talent-granted abilities are acquired and persisted.

# 20. Magical School Assignment in Class Design

Ninth Age has **eight magical schools**: **Chaos, Earth, Air, Water, Fire, Light, Shadow and Psychic**. Physical damage is separate and is not a ninth magical school. Chaos is primordial magic; Earth, Air, Water and Fire are elemental expressions; Light, Shadow and Psychic are spiritual expressions involving consciousness and soul.

- Magical schools are **not class-exclusive**. A class may access only a subset consistent with its identity (for example, Wildspeakers need not use Fire).
- A school describes the magic's nature, **not a fixed catalogue of effects**. Periodic damage, slows, casting disruption and other mechanics are not universally locked to one school; class expression governs actual ability design.
- Ordinary magical casting does **not** impose a universal instability/backlash/environmental penalty on gameplay. Deliberate manipulation near the magical field's limits and its gameplay consequences are part of the **Sorcerer** identity (Instability).
- Votary uses Light; Mystic Spirit and Mind inherit Shadow (soul) and Psychic (mind) as reference school associations pending the new toolkit pass. Shadow's negative moral and cultural associations are world lore and do not automatically prescribe a caster's morality or ability mechanics.
- Final school access and any multi-school interactions remain subject to class-specific review; do not infer school-specific spell names, effects or numerical resistances from this table alone.

# 21. Preliminary Cross-Class Capability Matrix (2026-10-14)

**Status:** Provisional coverage proposal, **not** locked ability lists or implementation instructions. Knockback is explicitly excluded, not merely unproposed. Martyr and Warden require full tank capability; Votary and Mystic need a fresh coverage audit.

**Legend:** `C` = intended core/base-class access; `T` = candidate through specialisation or talents (not necessarily every spec); `?` = undecided; `—` = not currently proposed (not an immutable prohibition).

**Columns:** Ex = Exemplar (former Fighter); Ag = Agent; Wa = Wayfarer; So = Sorcerer; Vo = Votary; My = Mystic; Oc = Occultist; Wi = Wildspeaker. Former Fighter, Duellist, Ranger, Sorcerer, Occultist and Naturalist allocations are carried forward as candidates except knockback; Votary/Mystic allocations require a new pass. `?` is used where redistribution is not approved.

Every class is assumed to have baseline direct offense and enough individual defence to function, whether or not it has healing or a particular control primitive. The matrix is a **coverage tool**, not an entitlement checklist.

### Crowd control and debuffs

| Capability | Ex | Ag | Wa | So | Vo | My | Oc | Wi |
|---|:--:|:--:|:--:|:--:|:--:|:--:|:--:|:--:|
| Stun | C | C | T | T | ? | ? | — | — |
| Root | — | — | C | T | ? | ? | T | C |
| Slow | T | C | C | C | ? | ? | — | C |
| Incapacitate / disorient | — | C | C | T | ? | ? | T | — |
| Fear / forced fleeing | T | — | — | — | ? | ? | C | — |
| Interrupt casting | C | C | C | C | ? | ? | T | T |
| Silence / spell lockout | — | T | — | C | ? | ? | C | — |
| Disarm | C | C | T | — | ? | ? | — | — |
| Knockback | — | — | — | — | — | — | — | — |
| Taunt | T | — | — | — | T | ? | — | T |
| Reduce enemy damage | C | T | — | — | ? | ? | C | T |
| Reduce physical defence | C | C | C | — | ? | ? | — | — |
| Increase magical vulnerability | — | — | — | C | ? | ? | C | T |
| Reduce healing received | — | C | T | — | ? | ? | C | — |
| Drain / disrupt resources | — | T | — | C | ? | ? | C | — |

### Healing, defence and group support

| Capability | Ex | Ag | Wa | So | Vo | My | Oc | Wi |
|---|:--:|:--:|:--:|:--:|:--:|:--:|:--:|:--:|
| Self-healing | T | — | T | T | ? | ? | T | C |
| Direct ally healing | — | — | — | T | ? | ? | — | C |
| Group healing | — | — | — | T | ? | ? | — | T |
| Healing over time | — | — | — | — | ? | ? | — | C |
| Absorption / magical barriers | T | — | — | C | ? | ? | T | T |
| Protect / intercept for allies | T | — | — | — | ? | ? | T | T |
| Cleanse harmful effects | — | — | T | T | ? | ? | T | C |
| Remove enemy buffs | — | T | — | C | ? | ? | C | T |
| Restore ally resources | — | — | — | T | ? | ? | T | T |
| Offensive group support | C | — | C | T | ? | ? | — | T |
| Defensive group support | T | — | — | T | ? | ? | — | C |
| Resurrection | — | — | — | — | ? | ? | — | T |
| Threat reduction / redirection | T | C | T | — | ? | ? | T | — |
| Control resistance / removal | C | T | T | T | ? | ? | — | T |

### Offensive and tactical mechanics

| Capability | Ex | Ag | Wa | So | Vo | My | Oc | Wi |
|---|:--:|:--:|:--:|:--:|:--:|:--:|:--:|:--:|
| Periodic damage | T | C | C | C | ? | ? | C | C |
| Area damage | T | T | C | C | ? | ? | T | C |
| Execute / finishing attacks | T | C | C | C | ? | ? | T | — |
| Charge / dash / leap | C | C | C | T | ? | ? | — | T |
| Stealth / concealment | — | C | T | T | ? | ? | — | — |
| Detect / track hidden targets | — | T | C | T | ? | ? | — | T |
| Traps | — | T | C | — | ? | ? | — | — |
| Persistent ground effects | — | — | C | T | ? | ? | T | C |
| Combat companions / summons | — | — | ? | — | ? | ? | T | T |
| Transformation / shapeshifting | — | — | — | — | ? | ? | — | T |
| Poison-based combat | — | C | T | — | ? | ? | T | T |
| Bleeding-focused combat | T | C | T | — | ? | ? | — | — |

### Equipment and fighting styles

| Capability | Ex | Ag | Wa | So | Vo | My | Oc | Wi |
|---|:--:|:--:|:--:|:--:|:--:|:--:|:--:|:--:|
| Dual wield | T | C | ? | — | ? | ? | — | — |
| Two-handed melee weapons | C | T | T | — | ? | ? | — | T |
| Shields | C | — | — | — | ? | ? | — | T |
| Bows / crossbows | T | T | C | — | ? | ? | — | — |
| Unarmed combat | T | T | — | — | ? | ? | — | T |

# 22. Review and Encounter Coverage Rules

Before locking a class toolkit:

- Check the overall roster for **healthy asymmetry**: some tools should be rare, and specialisations should feel different; avoid distributing every capability to every class.
- Check each intended tank and healer specialisation for **role completeness** at the levels where group encounters expect that role. The Dungeon and Group Content PDD expects flexible low-level parties and, at mid-level and above, a conventional 1 tank / 1 healer / 3 DPS party without prescribing classes.
- Audit every ordinary mandatory encounter function against **multiple feasible group compositions** without a named-class requirement. Some classes may solve the problem differently, including with positioning, damage prevention or alternative counters.
- Avoid unique, irreplaceable permanent group buffs that implicitly require all eight classes in a raid. Class-specific utility may be useful or advantageous without being required to access content or achieve normal success.
- Test in both solo and group scenarios. `C` and `T` do not imply equal output, cooldown, range, or reliability.

# 23. Dedicated Class PDDs

**Presentation authority:** [Radiant Slate Spell Icon Art Direction PDD](Spell-Icon-Art-Direction-PDD.md) specifies icon composition, unique silhouettes, painted backgrounds, small-scale validation and the Sorcerer benchmark set. Radiant Slate is the overall UI style; existing ArcaneSlate shader names are historical implementation details, not a competing theme.


Further class-specific design is maintained in [`class-design/`](class-design/). Each class document records current source-grounded identity and proposed specialisations, a candidate class-first toolkit and its share of the provisional capability matrix, differentiation, progression, and open issues. The roster and intended roles are agreed; drafts do not lock the final ability catalogue, equipment rules, school allocation or numerical balance. Manifestation's role remains open.
