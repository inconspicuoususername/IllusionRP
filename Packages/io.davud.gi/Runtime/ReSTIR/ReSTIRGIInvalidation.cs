// Tells ReSTIR GI that cached lighting is wrong where it can't see the change itself. Calls made during a frame apply
// to that frame's rendering.
using System.Collections.Generic;
using UnityEngine;

namespace ReSTIRGI
{
    public static class ReSTIRGIInvalidation
    {
        // Boxes per frame; more are merged into the last one.
        public const int MaxBoxes = 16;

        private static readonly List<Bounds> PendingBoxes = new();
        private static readonly HashSet<EntityId> PendingLights = new();
        private static readonly List<Bounds> TakenBoxes = new();
        private static readonly HashSet<EntityId> TakenLights = new();

        // Drops the history of pixels and samples inside the box.
        public static void Invalidate(Bounds bounds)
        {
            if (PendingBoxes.Count < MaxBoxes)
                PendingBoxes.Add(bounds);
            else
            {
                var last = PendingBoxes[^1];
                last.Encapsulate(bounds);
                PendingBoxes[^1] = last;
            }
        }

        // Drops the history this static light lit, as if it had changed. Dynamic lights are always live.
        public static void Invalidate(Light light)
        {
            if (light)
                PendingLights.Add(light.GetEntityId());
        }

        // This frame's boxes and lights; the pending ones start over.
        internal static List<Bounds> TakeBoxes()
        {
            TakenBoxes.Clear();
            TakenBoxes.AddRange(PendingBoxes);
            PendingBoxes.Clear();
            return TakenBoxes;
        }

        internal static HashSet<EntityId> TakeLights()
        {
            TakenLights.Clear();
            TakenLights.UnionWith(PendingLights);
            PendingLights.Clear();
            return TakenLights;
        }
    }
}
