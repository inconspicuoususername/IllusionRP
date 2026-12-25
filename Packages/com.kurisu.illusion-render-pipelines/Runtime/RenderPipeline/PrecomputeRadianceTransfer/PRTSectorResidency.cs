using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Illusion.Rendering.PRTGI
{
    internal sealed class PRTSectorResidency : IDisposable
    {
        /// <summary>
        /// Reads an evicted sector's shadow cache back to the CPU. Unity discards a finished readback's data after one
        /// frame, and residency is not updated every frame (PRT can be paused, or its camera may not render), so the
        /// data is copied in the completion callback instead of being polled for later.
        /// </summary>
        private sealed class PendingEviction
        {
            private readonly AsyncGPUReadbackRequest _request;
            private readonly uint _startFrame;
            public PRTSectorResident Resident { get; }
            public bool Finished { get; private set; }

            /// <summary>The shadow cache per light, or null when the readback failed.</summary>
            public Dictionary<EntityId, PRTWorldShadowCacheEntry[]> Cache { get; private set; }

            public PendingEviction(PRTSectorResident resident)
            {
                Resident = resident;
                _startFrame = PRTRelightFrame.Index;
                _request = AsyncGPUReadback.Request(resident.Lighting.ShadowCacheBuffer, OnReadback);
            }

            private void OnReadback(AsyncGPUReadbackRequest request)
            {
                if (!request.hasError) Cache = Resident.Lighting.SaveCache(request);
                Finished = true;
            }

            /// <summary>Returns whether the eviction has finished, waiting for it once it is overdue.</summary>
            public bool Poll()
            {
                if (!Finished && PRTRelightFrame.Index - _startFrame >= EvictionPatience) Wait();
                return Finished;
            }

            public void Wait()
            {
                if (Finished) return;
                _request.WaitForCompletion();
                // Without a callback by now there is no data to save; the eviction must still finish.
                Finished = true;
            }
        }

        private readonly PRTProbeVolumeAsset _asset;
        private readonly Dictionary<int, PRTSectorResident> _residents = new();
        private readonly Dictionary<int, Dictionary<EntityId, PRTWorldShadowCacheEntry[]>> _saved = new();
        private readonly List<PRTSectorResident> _completed = new();
        private const uint EvictionPatience = 4;
        private readonly List<PendingEviction> _evictions = new();
        private readonly HashSet<int> _protected = new();
        private int _reserved = -1;
        public long Bytes { get; private set; }
        public long PeakBytes { get; private set; }
        public int UploadedBytes { get; set; }
        public int Count => _residents.Count;
        public string Pressure { get; private set; }
        public IEnumerable<PRTSectorResident> Residents => _residents.Values;
        public PRTSectorResidency(PRTProbeVolumeAsset asset) => _asset = asset;

        public void BeginFrame(int near, int background, long budget)
        {
            // Edit Mode can leave readbacks pending indefinitely; a late eviction waits so the budget cannot deadlock.
            for (int i = _evictions.Count - 1; i >= 0; i--)
            {
                var eviction = _evictions[i];
                if (!eviction.Poll()) continue;
                _evictions.RemoveAt(i);
                CompleteEviction(eviction);
            }
            foreach (var resident in _completed)
            {
                Bytes -= resident.Bytes;
                _residents.Remove(resident.Index);
                resident.Dispose();
            }
            _completed.Clear();
            _protected.Clear();
            _protected.Add(near); _protected.Add(background);
            if (_reserved != near && _reserved != background) _reserved = -1;
            UploadedBytes = 0;
            Pressure = null;
            long retiring = 0;
            foreach (var resident in _residents.Values) if (resident.Evicting) retiring += resident.Bytes;
            while (Bytes - retiring > budget)
            {
                PRTSectorResident oldest = null;
                foreach (var candidate in _residents.Values)
                    if (!candidate.Evicting && !_protected.Contains(candidate.Index) &&
                        (oldest == null || candidate.LastUsed < oldest.LastUsed)) oldest = candidate;
                if (oldest == null) break;
                Evict(oldest);
                retiring += oldest.Bytes;
            }
            if (Bytes > budget) Pressure = $"{Bytes}/{budget} bytes allocated, including protected sectors and pending eviction.";
        }

        public bool Exceeds(int id, PRTRelightLightingSnapshot lights, long budget)
        {
            if (PRTSectorResident.Estimate(_asset.Sectors[id], lights) <= budget) return false;
            if (_reserved == id) _reserved = -1;
            Pressure = $"Sector {id} exceeds the {budget}-byte residency budget; rebake with smaller sectors.";
            return true;
        }

        public PRTSectorResident Request(int id, PRTRelightLightingSnapshot lights, long budget)
        {
            _protected.Add(id);
            if (_residents.TryGetValue(id, out var resident))
            {
                if (resident.Evicting) return null;
                if (!resident.Lighting.SetInput(lights))
                {
                    Evict(resident);
                    return null;
                }
                resident.LastUsed = PRTRelightFrame.Index;
                return resident;
            }
            if (_reserved >= 0 && _reserved != id)
            {
                Pressure = $"Sector {id} waits for sector {_reserved} to use the freed budget.";
                return null;
            }
            long bytes = PRTSectorResident.Estimate(_asset.Sectors[id], lights);
            if (Bytes + bytes > budget)
            {
                var victim = FindEvictable(id);
                if (victim != null)
                {
                    if (_protected.Contains(victim.Index)) _reserved = id;
                    Evict(victim);
                }
                Pressure = $"Sector {id} needs {bytes} bytes; {Bytes}/{budget} bytes allocated, including pending eviction.";
                return null;
            }
            if (_reserved == id) _reserved = -1;
            _saved.TryGetValue(id, out var cache);
            resident = new PRTSectorResident(id, _asset.Sectors[id], lights, cache) { LastUsed = PRTRelightFrame.Index };
            _residents.Add(id, resident);
            Bytes += resident.Bytes;
            PeakBytes = Math.Max(PeakBytes, Bytes);
            return resident;
        }

        // When the budget cannot hold every protected sector, one that has been relit since admission yields its
        // budget, and the requester keeps it reserved so near and background sectors alternate instead of stalling.
        private PRTSectorResident FindEvictable(int requester)
        {
            PRTSectorResident oldest = null, displaced = null;
            foreach (var candidate in _residents.Values)
            {
                if (candidate.Evicting || candidate.Index == requester) continue;
                if (!_protected.Contains(candidate.Index))
                {
                    if (oldest == null || candidate.LastUsed < oldest.LastUsed) oldest = candidate;
                }
                else if (candidate.Relit && (displaced == null || candidate.LastUsed < displaced.LastUsed)) displaced = candidate;
            }
            return oldest ?? displaced;
        }

        private void Evict(PRTSectorResident resident)
        {
            resident.Evicting = true;
            if (!resident.Ready) { _completed.Add(resident); return; }
            // An evicting sector is never relit again, so its cache holds the last frame's writes.
            _evictions.Add(new PendingEviction(resident));
        }

        private void CompleteEviction(PendingEviction eviction)
        {
            var resident = eviction.Resident;
            // A failed readback only costs cached visibility, which relighting rebuilds from the shadow maps. Keeping
            // the sector instead would block it, and the background sectors queued behind it, for good.
            if (eviction.Cache != null) _saved[resident.Index] = eviction.Cache;
            else IllusionLog.Warning($"PRT: Shadow cache readback failed for sector {resident.Index}; its cached shadows are lost.");
            _completed.Add(resident);
        }

        public void Dispose()
        {
            foreach (var eviction in _evictions) eviction.Wait();
            foreach (var resident in _residents.Values) resident.Dispose();
            _residents.Clear(); _saved.Clear(); _completed.Clear(); _evictions.Clear();
        }
    }
}
