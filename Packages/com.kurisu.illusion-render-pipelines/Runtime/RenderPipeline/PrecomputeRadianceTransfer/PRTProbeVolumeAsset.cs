using System;
using UnityEngine;

namespace Illusion.Rendering.PRTGI
{
    [PreferBinarySerialization]
    public class PRTProbeVolumeAsset : ScriptableObject, ISerializationCallbackReceiver
    {
        [SerializeField] private bool hasValidData;
        [SerializeField] private PRTProbeGrid grid;
        [SerializeField] private PRTBakeSignature signature;
        [SerializeField] private Bounds geometryBounds;
        [SerializeField] private int sectorWidth;
        [SerializeField, HideInInspector] private PRTProbeMetadata[] probes = Array.Empty<PRTProbeMetadata>();
        [SerializeField, HideInInspector] private PRTSectorData[] sectors = Array.Empty<PRTSectorData>();

        // Validating walks every surfel, brick and probe, which takes over 100 ms on a large bake. The inspectors ask on
        // every GUI event, so the result is kept until the baked data is replaced.
        [NonSerialized] private bool _isValidated;
        [NonSerialized] private bool _isValid;
        [NonSerialized] private string _invalidReason;

        public PRTProbeGrid Grid => grid;
        public PRTBakeSignature Signature => signature;
        public Bounds GeometryBounds => geometryBounds;
        public int SectorWidth => sectorWidth;
        public PRTProbeMetadata[] Probes => probes;
        public PRTSectorData[] Sectors => sectors;
        public int SectorIndex(int globalProbeId)
        {
            int x = globalProbeId / (grid.count.y * grid.count.z);
            int z = globalProbeId % grid.count.z;
            return x / sectorWidth * ((grid.count.z + sectorWidth - 1) / sectorWidth) + z / sectorWidth;
        }
        public int LocalProbeIndex(int globalProbeId)
        {
            var sector = sectors[SectorIndex(globalProbeId)];
            return Array.BinarySearch(sector.probeIds, globalProbeId);
        }
        public bool HasValidData => hasValidData;

        /// <summary>
        /// Checks that the baked data is complete and consistent. Only the first call after the data changes does the work.
        /// </summary>
        /// <param name="reason">Why the data can't be used, or null when it is valid.</param>
        public bool TryValidate(out string reason)
        {
            if (!_isValidated)
            {
                _isValid = ValidateBakedData(out _invalidReason);
                _isValidated = true;
            }

            reason = _invalidReason;
            return _isValid;
        }

        private bool ValidateBakedData(out string reason)
        {
            if (!hasValidData) { reason = "The probe volume has not been baked."; return false; }
            return PRTDataValidation.Validate(grid, sectorWidth, signature.sampleCount, probes, sectors, out reason);
        }

        void ISerializationCallbackReceiver.OnBeforeSerialize() { }

        // Loading, reimporting and undo all replace the data without going through SetBakedData.
        void ISerializationCallbackReceiver.OnAfterDeserialize() => _isValidated = false;

        public void SetBakedData(PRTProbeGrid layout, PRTBakeSignature inputSignature, Bounds bounds, int width, PRTProbeMetadata[] metadata, PRTSectorData[] data)
        {
            if (!PRTDataValidation.Validate(layout, width, inputSignature.sampleCount, metadata, data, out string reason)) throw new ArgumentException(reason, nameof(data));
            grid = layout;
            signature = inputSignature;
            geometryBounds = bounds;
            sectorWidth = width;
            probes = metadata;
            sectors = data;
            hasValidData = true;
            _isValidated = false;
        }
        public void Clear()
        {
            hasValidData = false;
            _isValidated = false;
            probes = Array.Empty<PRTProbeMetadata>();
            sectors = Array.Empty<PRTSectorData>();
        }
    }
}
