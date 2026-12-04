// libKtx: the C entry points Brutal.Ktx binds to (Brutal.Ktx/Generated, "ktxTexture_*1"), over KhronosGroup/KTX-Software's
// reader library. Many of them are macros in ktx.h (calls through the texture's vtable), which is why the bindings need
// real functions.
#include <ktx.h>
#include <cstdint>

#if defined(_WIN32)
#define BF_KTX_EXPORT extern "C" __declspec(dllexport)
#else
#define BF_KTX_EXPORT extern "C" __attribute__((visibility("default")))
#endif

BF_KTX_EXPORT KTX_error_code ktxTexture_CreateFromMemory1(const ktx_uint8_t* bytes, ktx_size_t size, ktx_uint32_t flags, ktxTexture** texture)
{ return ktxTexture_CreateFromMemory(bytes, size, flags, texture); }
BF_KTX_EXPORT KTX_error_code ktxTexture1_CreateFromMemory1(const ktx_uint8_t* bytes, ktx_size_t size, ktx_uint32_t flags, ktxTexture1** texture)
{ return ktxTexture1_CreateFromMemory(bytes, size, flags, texture); }
BF_KTX_EXPORT KTX_error_code ktxTexture2_CreateFromMemory1(const ktx_uint8_t* bytes, ktx_size_t size, ktx_uint32_t flags, ktxTexture2** texture)
{ return ktxTexture2_CreateFromMemory(bytes, size, flags, texture); }
BF_KTX_EXPORT void ktxTexture_Destroy1(ktxTexture* texture) { ktxTexture_Destroy(texture); }
BF_KTX_EXPORT ktx_uint8_t* ktxTexture_GetData1(ktxTexture* texture) { return ktxTexture_GetData(texture); }
BF_KTX_EXPORT ktx_size_t ktxTexture_GetDataSize1(ktxTexture* texture) { return ktxTexture_GetDataSize(texture); }
BF_KTX_EXPORT ktx_size_t ktxTexture_GetDataSizeUncompressed1(ktxTexture* texture) { return ktxTexture_GetDataSizeUncompressed(texture); }
BF_KTX_EXPORT ktx_uint32_t ktxTexture_GetRowPitch1(ktxTexture* texture, ktx_uint32_t level) { return ktxTexture_GetRowPitch(texture, level); }
BF_KTX_EXPORT ktx_uint32_t ktxTexture_GetElementSize1(ktxTexture* texture) { return ktxTexture_GetElementSize(texture); }
BF_KTX_EXPORT KTX_error_code ktxTexture_GetImageOffset1(ktxTexture* texture, ktx_uint32_t level, ktx_uint32_t layer, ktx_uint32_t faceSlice, ktx_size_t* offset)
{ return ktxTexture_GetImageOffset(texture, level, layer, faceSlice, offset); }
BF_KTX_EXPORT ktx_size_t ktxTexture_GetImageSize1(ktxTexture* texture, ktx_uint32_t level) { return ktxTexture_GetImageSize(texture, level); }
BF_KTX_EXPORT ktx_size_t ktxTexture_GetLevelSize1(ktxTexture* texture, ktx_uint32_t level) { return ktxTexture_GetLevelSize(texture, level); }
BF_KTX_EXPORT ktx_bool_t ktxTexture_NeedsTranscoding1(ktxTexture* texture) { return ktxTexture_NeedsTranscoding(texture); }
BF_KTX_EXPORT KTX_error_code ktxTexture_LoadImageData1(ktxTexture* texture, ktx_uint8_t* buffer, ktx_size_t size)
{ return ktxTexture_LoadImageData(texture, buffer, size); }
// VkFormat of a KTX 2 texture (KTX 1 textures carry OpenGL formats instead; the engine loads KTX 2).
BF_KTX_EXPORT uint32_t ktxTexture_GetVkFormat1(ktxTexture* texture)
{ return texture->classId == ktxTexture2_c ? reinterpret_cast<ktxTexture2*>(texture)->vkFormat : 0u; }
BF_KTX_EXPORT uint32_t ktxTexture2_GetVkFormat1(ktxTexture2* texture) { return texture->vkFormat; }
