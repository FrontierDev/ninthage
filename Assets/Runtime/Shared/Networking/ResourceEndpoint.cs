using Game.Shared.Runtime.Actors;
using System;

namespace Game.Shared.Networking
{
    /// <summary>Notifies client presentation when replicated resources change.</summary>
    public static class ResourceEndpoint
    {
        /// <summary>Raised after a resource entry or batch has been applied on the client.</summary>
        public static Action<Actor, ActorResourceContainer> onResourcesUpdated;
    }
}
