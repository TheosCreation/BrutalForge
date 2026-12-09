// Replaces gpu-tier.glsl on low-end GPUs (see there). World shader: lighting per vertex (Gouraud) with ambient, retro
// banding and fog but no real-time shadows, specular, headlamp, weather or reflection probes; triplanar mapping
// from the dominant axis only; no snow or deferred lighting pass. Reveal and hologram colouring only in the variant for
// draws that use them. Sky: a two-octave cloud roof.
#define LOW_END_GPU
