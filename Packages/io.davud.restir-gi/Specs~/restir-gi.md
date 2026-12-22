# ReSTIR GI

| Field | Value |
|---|---|
| Status | Living, phase 0 |
| Date | 2026-12-22 |
| Plan | `Docs/rtgi-rework.md` in KIY (phases, measurements) |
| Related | IllusionRP specs: Ray Traced Global Illumination (external implementation), Inline Ray Tracing (declared programs), Ray Tracing Scene |

Ray traced indirect lighting for IllusionRP, replacing its built-in ray traced GI. This file describes the design as it is
now; the plan and the numbers live in the KIY doc.

## Boundary with IllusionRP

- **Registration.** `ReSTIRGIRegistration` registers with `ExternalRayTracedLighting` on load. IllusionRP's renderer
  feature creates it next to its own ray tracing passes, when its Ray Traced Global Illumination capability is on.
- **Activation.** Active for a camera while the `ReSTIR GI` volume component is enabled. It then replaces the built-in
  ray traced GI and SSGI for that camera; the built-in one runs as before when it's off.
- **Scene.** It updates and builds IllusionRP's ray tracing world for the camera (layers and the sun's angular size
  from IllusionRP's Path Tracing volume) and binds its inline records (`PathTracingWorld.BindInline`).
- **Programs.** Ray query programs are declared with `PathTracingInlineProgramAttribute` in `ReSTIRGIRegistration.cs`
  and compiled by Tools/IllusionRP/Generate Inline Evaluators, with the material evaluators in. Until they're
  generated and built, the GI is off and the reason is logged once.
- **Hit shading.** `PathTracingInlineTraceHit` then `PathTracingInlineShadeHit` give the hit's surface record
  (`IllusionPathPayload`).
- **Output.** `_IndirectDiffuseTexture`, read by the lit shaders.
- All IllusionRP types it uses are internal to IllusionRP (`InternalsVisibleTo("ReSTIRGI")`).

## Inputs

- Depth: IllusionRP's depth pyramid (mip 0). Normals: URP's camera normals texture (world space).
- `ReSTIRGIConstants` (one-element structured buffer): pixel-to-world transform relative to the camera (with jitter),
  camera position, far depth value, ray bias, debug view, frame index.

## Current behaviour (phase 0)

- One cosine-distributed ray per pixel from the visible surface, shaded at its hit.
- No indirect light yet: `_IndirectDiffuseTexture` is black while ReSTIR GI is active.
- Debug views (volume): the hit's diffuse colour, shading normal, distance and emission, drawn over the final image.
  Misses show dark blue, hits on geometry without a material evaluator magenta.

## Files

- `Runtime/ReSTIRGISettings.cs`: volume component.
- `Runtime/ReSTIRGIRegistration.cs`: registration and program declarations.
- `Runtime/ReSTIRGILighting.cs`: activation, scene update, pass enqueueing.
- `Runtime/ReSTIRGITracePass.cs`: constants and the trace dispatch.
- `Runtime/ReSTIRGIDebugPass.cs`: debug view blit.
- `Shaders/Common.hlsl`: constants, surface reconstruction, random numbers, sampling.
- `Shaders/HitDebug.hlsl`: the hit debug program.
- `Tools~/`: measurement scripts (see its README).
