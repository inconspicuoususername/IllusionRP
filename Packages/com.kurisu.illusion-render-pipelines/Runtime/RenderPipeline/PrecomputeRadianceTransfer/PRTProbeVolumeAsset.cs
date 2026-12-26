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

        // Which probes each voxel sees, see PRTVisibilityGrid. Empty in assets baked without it.
        [SerializeField, HideInInspector] private int visibilitySubdivision;
        [SerializeField, HideInInspector] private byte[] visibility = Array.Empty<byte>();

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

        /// <summary>
        /// Voxels per probe cell and axis in the baked probe visibility, or 0 when there is none.
        /// </summary>
        public int VisibilitySubdivision => visibilitySubdivision;
        public byte[] Visibility => visibility;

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
            if (!PRTVisibilityGrid.Matches(grid, visibilitySubdivision, visibility))
            {
                reason = "Probe visibility does not match the probe grid. Rebake the transport.";
                return false;
            }
            return PRTDataValidation.Validate(grid, sectorWidth, signature.sampleCount, probes, sectors, out reason);
        }

        void ISerializationCallbackReceiver.OnBeforeSerialize() { }

        // Loading, reimporting and undo all replace the data without going through SetBakedData.
        void ISerializationCallbackReceiver.OnAfterDeserialize() => _isValidated = false;

        public void SetBakedData(PRTProbeGrid layout, PRTBakeSignature inputSignature, Bounds bounds, int width, PRTProbeMetadata[] metadata, PRTSectorData[] data,
            int subdivision, byte[] probeVisibility)
        {
            if (!PRTDataValidation.Validate(layout, width, inputSignature.sampleCount, metadata, data, out string reason)) throw new ArgumentException(reason, nameof(data));
            if (!PRTVisibilityGrid.Matches(layout, subdivision, probeVisibility))
                throw new ArgumentException("Probe visibility does not match the probe grid.", nameof(probeVisibility));
            grid = layout;
            signature = inputSignature;
            geometryBounds = bounds;
            sectorWidth = width;
            probes = metadata;
            sectors = data;
            visibilitySubdivision = subdivision;
            visibility = probeVisibility;
            hasValidData = true;
            _isValidated = false;
        }
        public void Clear()
        {
            hasValidData = false;
            _isValidated = false;
            probes = Array.Empty<PRTProbeMetadata>();
            sectors = Array.Empty<PRTSectorData>();
            visibilitySubdivision = 0;
            visibility = Array.Empty<byte>();
        }
    }
}
