### Issues

- High amounts of noise in a larger room (LevelPrototype scene). See `noise.avif`/`noise_2.avif` (denoiser off) and `noise1.mp4` (denoiser on)
  - With denoiser on, the GI'd surfaces become fluid-y and mottled, indicating shifting noise and poor sample reuse. May need higher sample counts.
  - Possibly solved by the irradiance/radiance hash grids, but any time the light setup changes this will be the issue.
  - What we'd possibly need is to have variable sample counts. Essentially the disocclusion boost, but any time the light setup changes, its generalized so that a larger area gets a bigger boost to get rid of the noise asap, while a smaller one gets a smaller boost, etc.
- `new_area.mp4` shows that a newly seen area is still very mottled. Related to the larger room issue above, as its that room that comes into view.
- `mottling1.mp4` shows screen frontier issue as identified before (should be fixed by Phase 5)
- Missing ReBLUR, ReLAX is present only.


### Notes
- Could be worth reading into the options that NVIDIA has in RTX Remix (https://docs.omniverse.nvidia.com/kit/docs/rtx_remix/1.6.0/docs/runtimeinterface/renderingtab/remix-runtimeinterface-rendering-denoising.html) to gain more ideas what do with the GI 