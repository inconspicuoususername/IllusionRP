# ReSTIR GI

| Field | Value |
|---|---|
| Status | Living, phase 1 (sampling without reuse, RELAX) |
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
- **Regeneration** must happen outside play mode: programs regenerated during play write nothing until it restarts.
- All IllusionRP types it uses are internal to IllusionRP (`InternalsVisibleTo("ReSTIRGI")`).

## Inputs

- Depth: IllusionRP's depth pyramid (mip 0). Normals: URP's camera normals texture (world space).
- `ReSTIRGIConstants` (one-element structured buffer): pixel-to-world transform relative to the camera (with jitter),
  camera position, far depth value, ray bias, debug view, frame index, light count, bounces, accumulation state.
- Lights (`ReSTIRGILights`): every active point, spot and directional light with intensity above 0, up to 64, found
  once per frame. Colour is linear colour times intensity (and colour temperature) times pi. Spot cookies (2D) are
  resampled into a 256x256 texture array, up to 8 distinct cookies. Rectangle lights and the environment aren't
  evaluated yet.

## Estimate

- Per pixel, one cosine-distributed path from the visible surface. With cosine sampling, the radiance it brings back
  estimates the irradiance over pi that the lit shaders multiply by albedo (as with SH probes).
- At each hit: the material's emission, plus the hit's diffuse albedo over pi times the direct irradiance of every
  light. Each light that can reach the hit gets its own shadow ray. URP's raster formulas: inverse square with a smooth
  window at the range, spot ramp `saturate(cos * x + y)^2` from the outer to the inner angle, the cookie projected over
  the outer cone. Shadow rays use the shadow instance mask and pass through transmissive surfaces with their tint.
- Hits are Lambertian: no specular lobe at the hit yet. `bounces` sets how many surfaces a path visits (1 by default);
  later bounces are cosine sampled with the albedo as throughput.
- No reuse yet.

## Denoising

- NRD RELAX (diffuse) through IllusionRP's denoiser backend (`IRayTracedGIDenoiser`), per camera. Off while
  accumulating or showing a debug view.
- The sampling program writes the guides: view-space z (beyond the denoising range, the far plane, where there's no
  surface), normal with roughness 1, URP's motion vectors, and the estimate packed with its first hit distance.
- Confidence is all ones (no change signal yet). RELAX's anti-firefly is off by default (`antiFirefly`): the rare
  bright samples carry real light, and it removed about a third of it.
- `ReSTIRGIComposite.compute` (Resources) unpacks the result and applies exposure into `Output`.

## Outputs and reference

- Per camera (`ReSTIRGICamera`): `Radiance` (this frame's estimate, unexposed, alpha the first hit distance),
  `Accumulation` and `Output` (exposed; published as `_IndirectDiffuseTexture`).
- With `accumulate` on, `Output` is the running mean, restarted when the view, projection, lights, bounces or scene
  transforms change. The camera records what last restarted it. This is the reference for measurements.
- Debug views (volume): the hit's diffuse colour, shading normal, distance and emission, and the direct diffuse light
  leaving the visible surface as the hits evaluate it (its albedo from a camera ray), exposed, to compare with raster. Drawn over the final image. While one is shown, indirect diffuse is
  black. Misses show dark blue, hits on geometry without a material evaluator magenta.

## Files

- `Runtime/ReSTIRGISettings.cs`: volume component.
- `Runtime/ReSTIRGIRegistration.cs`: registration and program declarations.
- `Runtime/ReSTIRGILighting.cs`: activation, scene update, pass enqueueing.
- `Runtime/ReSTIRGITracePass.cs`: constants and the trace dispatch.
- `Runtime/ReSTIRGILights.cs`: the light list and cookie array.
- `Runtime/ReSTIRGICamera.cs`: per-camera targets and the reference accumulation.
- `Runtime/ReSTIRGIDebugPass.cs`: debug view blit.
- `Runtime/ReSTIRGICapturePass.cs`: copies the camera colour after opaques while `ReSTIRGILighting.Capture` is on, with
  the debug view, for measurements.
- `Runtime/Resources/ReSTIRGIComposite.compute`: denoiser output to the lit shaders' input.
- `Shaders/Common.hlsl`: constants, surface reconstruction, random numbers, sampling.
- `Shaders/Lights.hlsl`: light evaluation and shadow rays.
- `Shaders/Sample.hlsl`: the GI estimate.
- `Shaders/HitDebug.hlsl`: the debug view program.
- `Tools~/`: measurement scripts (see its README).
