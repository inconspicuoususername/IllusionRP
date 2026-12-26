#if UNITY_EDITOR
using System.Collections.Generic;
using UnityEngine;

namespace Illusion.Rendering.PRTGI
{
    /// <summary>
    /// Finds the probe each surfel takes its bounce light from: the closest valid probe in the whole volume whose rays hit
    /// the surface there. Such a probe is sure to see the surfel, while the closest probe overall is often behind a wall.
    /// Sectors have their own copy of a surface that several of them see. They all have to agree on the probe, or the same
    /// surface would be brighter in one sector than in the next, which shows up as steps in the light.
    /// </summary>
    internal sealed class PRTFeedbackProbes
    {
        private readonly Dictionary<PRTSurfelKey, Candidate> _closest = new();

        private readonly struct Candidate
        {
            public readonly int Probe;
            public readonly float Distance;

            public Candidate(int probe, float distance)
            {
                Probe = probe;
                Distance = distance;
            }
        }

        public void Add(PRTSurfelKey surfel, int probe, float distance)
        {
            // Equal distances go to the lower index, so that the order of the sectors doesn't matter.
            if (!_closest.TryGetValue(surfel, out Candidate current) || distance < current.Distance ||
                (distance == current.Distance && probe < current.Probe))
                _closest[surfel] = new Candidate(probe, distance);
        }

        public void Add(PRTFeedbackProbes other)
        {
            foreach (KeyValuePair<PRTSurfelKey, Candidate> entry in other._closest)
                Add(entry.Key, entry.Value.Probe, entry.Value.Distance);
        }

        /// <summary>
        /// Index of the probe within the whole volume, or -1 when only invalid probes hit the surface.
        /// </summary>
        public int Find(PRTSurfelKey surfel) => _closest.TryGetValue(surfel, out Candidate closest) ? closest.Probe : -1;
    }
}
#endif
