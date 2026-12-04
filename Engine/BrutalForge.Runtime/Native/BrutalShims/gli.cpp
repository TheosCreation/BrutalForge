// libgli: the C entry points Brutal.Gli binds to (Brutal.Gli/Gli.cs, PInvoke class), over g-truc/gli, which is header-only.
// A texture handle is a heap-allocated gli::texture; release() frees it.
#include <gli/gli.hpp>
#include <cstdint>

#if defined(_WIN32)
#define BF_GLI_EXPORT extern "C" __declspec(dllexport)
#else
#define BF_GLI_EXPORT extern "C" __attribute__((visibility("default")))
#endif

namespace
{
struct Int3 { int32_t x, y, z; };
Int3 ToInt3(gli::extent3d extent) { return {extent.x, extent.y, extent.z}; }
gli::texture* Wrap(gli::texture texture) { return texture.empty() ? nullptr : new gli::texture(texture); }
}

BF_GLI_EXPORT gli::texture* load(const char* fileName) { return Wrap(gli::load(fileName)); }
BF_GLI_EXPORT gli::texture* loadFromMemory(const char* data, int64_t size) { return Wrap(gli::load(data, static_cast<std::size_t>(size))); }
BF_GLI_EXPORT void release(gli::texture* texture) { delete texture; }
BF_GLI_EXPORT void* data(gli::texture* texture) { return texture->data(); }
BF_GLI_EXPORT void* imagedata(gli::texture* texture, int64_t level, int64_t layer, int64_t face)
{
    return texture->data(static_cast<std::size_t>(layer), static_cast<std::size_t>(face), static_cast<std::size_t>(level));
}
BF_GLI_EXPORT int64_t size(gli::texture* texture) { return static_cast<int64_t>(texture->size()); }
BF_GLI_EXPORT int64_t levelsize(gli::texture* texture, int64_t level) { return static_cast<int64_t>(texture->size(static_cast<std::size_t>(level))); }
BF_GLI_EXPORT Int3 extent(gli::texture* texture, int64_t level) { return ToInt3(texture->extent(static_cast<std::size_t>(level))); }
BF_GLI_EXPORT int32_t format(gli::texture* texture) { return static_cast<int32_t>(texture->format()); }
BF_GLI_EXPORT int64_t layers(gli::texture* texture) { return static_cast<int64_t>(texture->layers()); }
BF_GLI_EXPORT int64_t levels(gli::texture* texture) { return static_cast<int64_t>(texture->levels()); }
BF_GLI_EXPORT int64_t faces(gli::texture* texture) { return static_cast<int64_t>(texture->faces()); }
BF_GLI_EXPORT int32_t target(gli::texture* texture) { return static_cast<int32_t>(texture->target()); }
BF_GLI_EXPORT int64_t blocksize(gli::texture* texture) { return static_cast<int64_t>(gli::block_size(texture->format())); }
BF_GLI_EXPORT Int3 blockextent(gli::texture* texture) { return ToInt3(gli::block_extent(texture->format())); }
BF_GLI_EXPORT uint8_t iscompressed(gli::texture* texture) { return gli::is_compressed(texture->format()) ? 1 : 0; }
BF_GLI_EXPORT int64_t rowpitch(gli::texture* texture, int64_t level)
{
    // Bytes per row of blocks: blocks across the level's width times the block size.
    auto format = texture->format();
    auto width = texture->extent(static_cast<std::size_t>(level)).x;
    auto blockWidth = gli::block_extent(format).x;
    return static_cast<int64_t>((width + blockWidth - 1) / blockWidth) * static_cast<int64_t>(gli::block_size(format));
}
