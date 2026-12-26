# Measurement scripts

Run the `.cs` files with the Unity editor MCP's `script_eval` (file parameter), the Python with `python3 -I`.
Unity ignores this folder (`Tools~`).

- `setup.cs`: in play mode, hosts, turns the flashlight on and DLSS RR off. Run again until it returns "ready".
- `restir_on.cs`: turns ReSTIR GI on in the global volume's runtime profile, with settings from the AppDomain
  value "restir" (for example "view=None,accumulate=1,bounces=1"). Runtime profile only: changes don't reach the asset.
- `status.cs`: per camera, the frames in the reference accumulation and why it last restarted.
- `readback.cs`: writes a per-camera texture (Radiance, Accumulation, Output) to a float32 file for the Python scripts.
- `snapshot.cs`: restarts the accumulation and writes it at exactly N frames (for noise against a reference).
- `denoised.cs`: writes the denoised GI (before exposure) to a float32 file.
- `sweep.cs`: a list of accumulations, one per settings string, each after 120 frames for the history to settle.
- `bias.py`: mean, per-block mean and relative RMS of accumulations against a reference (bias and noise of a mode).
- `editor.sh`: start or kill the editor by PID, bounded. Ask before killing it.
- `noise.py`: blotch metric for game view captures (band-pass luminance energy on flat pixels).
- `diff.py`: error of a frame in motion against the converged frame at the same pose (blotch, grain, lag).
- `motion.cs`: the motion test. Turns the local player left at a fixed rate per rendered frame (fixed 60 Hz frame time)
  and writes the GI of every frame, then holds listed poses still and writes the converged GI there. Rotation only, so
  new pixels only appear at the left edge. `lamp=frozen` keeps the flashlight where it was when the turn started
  (new surfaces only); `lamp=follow` uses the game's aim, and the references replay the lamp pose and intensity of
  their frame, so what's left is the GI's own lag. `signal=Radiance` measures the raw reuse output against the accumulation.
- `motion.py`: error of the motion frames by pixel age (frames since the direction came into view), with a floor
  (two still frames against each other); writes motion | reference | band-pass error pictures.
- `lightstep.cs` / `lightstep.py`: step response to a light change in a still view: turns the flashlight by an angle
  once, or switches off lights by name (`off=CeilingLight`), and writes the GI at given frames after; the last one is the
  settled reference. Angle 0 without `off` measures the still view's own noise over time.
- `changestats.cs`: statistics of this frame's change signal and denoiser confidence (run twice: request, read).
- `frametime.cs`: mean whole-frame time over 300 frames (run twice).
- `setup.cs` also labels the flashlight's lamp `ReSTIRGIDynamicLight` until the prefab carries it.
- `relax.cs`: overrides RELAX settings (history fix, pre-blur, anti-firefly, ...) through
  `VulkanRayTracedGIDenoiser.RelaxOverride`.

`old/` holds the scripts used on IllusionRP's previous ray traced GI (Docs/rtgi-rework.md in KIY, sections 1b and 1c).
They read that implementation's buffers and volume and write to old session scratchpad paths, so they only work there
as they are, but their methods carry over:

- `converge.cs`, `queue.cs`, `convstatus.cs`, `run_conv.sh`: converge the raw GI (denoiser off) per mode and save it.
- `bias.py`, `ratios.py`, `analyze.py`, `noisecmp.py`: bias of each mode and noise of a short average against a reference.
- `baseline.cs`, `confstats.cs`, `repeat.cs`, `fps.cs`: light change and confidence readbacks, frame time.
- `fireflies*.py`, `ff_load.py`, `dump.cs`, `nee.py`: per-sample dumps; `nee.py` is the light-at-the-hit test from 1c.
