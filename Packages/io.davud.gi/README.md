# GI for IllusionRP

Real-time global illumination for Unity's Universal Render Pipeline, built on [IllusionRP](https://github.com/AkiKurisu/IllusionRP). It has two techniques, so that one scene works on machines with and without ray tracing:

| | ReSTIR GI | PRT |
|---|---|---|
| What it does | Traces rays every frame and reuses samples between pixels and frames | Bakes how light travels between surfaces and probes, and relights that while the game runs |
| Needs | Ray queries (Vulkan or Direct3D 12) | Compute shaders to run, ray tracing to bake |
| Lights can move and change | Yes | Yes |
| Geometry can move | Yes | No, it is baked |

Where both are available, ReSTIR GI is used and PRT stands in while it can't run.

## Where the code comes from

- **ReSTIR GI** (`Runtime/ReSTIR`, `Shaders/ReSTIR`) was written for this package.
- **PRT** (`Runtime/PRT`, `Editor/PRT`, `Shaders/PRT`) started as IllusionRP's PRTGI by AkiKurisu. What was added since:
  - Baked probe visibility, which keeps light from leaking through walls: `PRTVisibilityGrid.cs` and `PRTBakeVisibility.hlsl`. The lookup is `ProbeVisibility.hlsl` in IllusionRP, see below.
  - Bounce light from a probe that sees the surface: `PRTFeedbackProbes.cs`.
  - Rectangle lights, with their shadows.
  - Baking on Vulkan and Linux.

## Requirements

The package needs [this fork of IllusionRP](https://github.com/inconspicuoususername/IllusionRP), which has the interfaces it plugs into. The original doesn't have them.

IllusionRP's lit shaders, SSGI and fog include the probe lookup, and a shader include can't be optional. So the lookup (`ShaderLibrary/PrecomputeRadianceTransfer`) and the bindings it reads stay in IllusionRP, and everything that produces the data is here:

- `IPrecomputedLighting`: PRT. Without a package that provides it, IllusionRP publishes empty data and its shaders use their next source of indirect light.
- `IExternalRayTracedLighting`: ReSTIR GI.

On Vulkan, tracing needs [unity-vulkan-rt](https://github.com/inconspicuoususername/unity-vulkan-rt). Run `Tools/IllusionRP/Generate Inline Evaluators` once, and again after shaders or materials change.

## Design notes

- [ReSTIR GI](Specs~/restir-gi.md)
- [PRT](Specs~/precomputed-radiance-transfer.md)
- [Adaptive probe grid](Specs~/adaptive-probe-grid.md), a plan that isn't built yet

## License

[Unity Companion License](LICENSE.md), like IllusionRP.
