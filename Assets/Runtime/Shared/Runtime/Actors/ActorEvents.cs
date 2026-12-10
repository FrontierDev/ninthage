using Game.Shared.Data;
using Game.Shared.Persistence;
using Game.Shared.Runtime.Spellcasting;
using PurrNet;
using System;
using UnityEngine;

using Game.Shared.Data.ClassBehaviours;
namespace Game.Shared.Runtime.Actors
{
    /// <summary>Exposes actor combat and spell events to shared systems.</summary>
    public class ActorEvents : NetworkBehaviour
    {
        private ClassBehaviour _activeClassBehaviour;
        // Server events
        /// <summary>Raised when the actor's auto attack hits.</summary>
        public Action<SpellContext, Actor> onServerAutoAttackHit;
        /// <summary>Raised when the actor is hit by an auto attack.</summary>
        public Action<SpellContext, Actor> onServerAutoAttackTaken;
        /// <summary>Raised when the actor finishes casting a spell.</summary>
        public Action<SpellContext> onServerSpellCastComplete;

        // Client events
        /// <summary>Raised when the actor's auto attack hits on the client.</summary>
        public Action<SpellContext, Actor> onClientAutoAttackHit;
        /// <summary>Raised when the actor is hit by an auto attack on the client.</summary>
        public Action<SpellContext, Actor> onClientAutoAttackTaken;
        /// <summary>Raised when the actor finishes casting a spell on the client.</summary>
        public Action<SpellContext> onClientSpellCastComplete;

        /// <summary>Loads the class behavior event handlers from persisted character data.</summary>
        public void LoadClassEvents(CharacterData data)
        {
            var behaviour = ClassDefinitionLibrary.Instance.GetDefinition(data.ClassID).ClassBehaviour;
            if (behaviour == null)
                return;
            if (_activeClassBehaviour != null)
                throw new InvalidOperationException("Class events are already active.");
            _activeClassBehaviour = behaviour;
            try
            {
                behaviour.OnActivate(GetComponent<PlayerActor>());
            }
            catch
            {
                UnloadClassEvents();
                throw;
            }
        }

        /// <summary>Deactivates the actor's active class behavior once.</summary>
        public void UnloadClassEvents()
        {
            ClassBehaviour behaviour = _activeClassBehaviour;
            _activeClassBehaviour = null;
            if (behaviour != null)
                behaviour.OnDeactivate(GetComponent<PlayerActor>());
        }
    }
}
