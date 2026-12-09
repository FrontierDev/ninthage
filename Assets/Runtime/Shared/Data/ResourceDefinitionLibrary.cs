using System;
using UnityEngine;

namespace Game.Shared.Data
{
    /// <summary>Central library of resource definitions.</summary>
    [CreateAssetMenu(fileName = "ResourceDefinitionLibrary", menuName = "NinthAge/Definition Libraries/Resource")]
    public class ResourceDefinitionLibrary : DataDefinitionLibrary<ResourceDefinition>
    {
        private static ResourceDefinitionLibrary _instance;

        /// <summary>Gets the library published by <see cref="GameContentBootstrap"/>.</summary>
        public static ResourceDefinitionLibrary Instance
        {
            get
            {
                if (_instance == null)
                    throw new InvalidOperationException(
                        "ResourceDefinitionLibrary was accessed before GameContentBootstrap initialization.");

                return _instance;
            }
        }

        internal static void Initialize(ResourceDefinitionLibrary library)
        {
            if (library == null)
                throw new ArgumentNullException(nameof(library));
            if (_instance != null)
                throw new InvalidOperationException("ResourceDefinitionLibrary is already initialized.");

            _instance = library;
        }

        /// <summary>Resets the singleton instance.</summary>
        public static void ResetInstance()
        {
            _instance = null;
        }
    }
}
