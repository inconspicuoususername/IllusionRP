// Labels a light that changes every frame (a flashlight, a flickering lamp). ReSTIR GI evaluates it live at reused
// samples instead of caching it, so it never lags and its changes don't throw away history lit by other lights.
using UnityEngine;

namespace ReSTIRGI
{
    [RequireComponent(typeof(Light))]
    [DisallowMultipleComponent]
    public sealed class ReSTIRGIDynamicLight : MonoBehaviour
    {
    }
}
