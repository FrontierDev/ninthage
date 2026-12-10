using System;

namespace Game.Shared.Networking
{
    /// <summary>Contains one resource's current authoritative capacities and value.</summary>
    [Serializable]
    public struct ResourceSnapshotEntry
    {
        /// <summary>Gets or sets the resource identifier.</summary>
        public string ResourceID;
        /// <summary>Gets or sets the intrinsic maximum.</summary>
        public float IntrinsicMaximum;
        /// <summary>Gets or sets the effective maximum.</summary>
        public float EffectiveMaximum;
        /// <summary>Gets or sets the current value.</summary>
        public float CurrentValue;
    }

    /// <summary>Contains a batch of resource entries for one replication audience.</summary>
    [Serializable]
    public struct ResourceSnapshot
    {
        /// <summary>Gets or sets the resource entries.</summary>
        public ResourceSnapshotEntry[] Entries;
    }
}
