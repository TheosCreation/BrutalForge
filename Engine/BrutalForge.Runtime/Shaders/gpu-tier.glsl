// The world shader's GPU tier. This default keeps every feature; on low-end GPUs (DeviceTier.Low) the renderer
// includes gpu-tier-low.glsl instead, which defines LOW_END_GPU to compile out the costliest paths. Their compilers run
// switched-off branches of a shader this size anyway, so a uniform alone does not save the time.
