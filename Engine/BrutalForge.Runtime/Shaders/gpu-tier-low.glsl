// Replaces gpu-tier.glsl on low-end GPUs (see there). World shader: lighting per vertex (Gouraud) with ambient, retro
// banding and fog but no real-time shadows, specular, headlamp, weather or reflection probes; triplanar mapping
// from the dominant axis only; no snow, reveal/hologram colouring
// (a reveal still cuts the model in) or deferred lighting pass. Sky: a two-octave cloud roof.
#define LOW_END_GPU
