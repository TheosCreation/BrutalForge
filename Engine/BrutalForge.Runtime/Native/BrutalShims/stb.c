// libstb: stb_image and stb_image_write with their public functions exported (the stbi_* names Brutal.Stb binds to).
#if defined(_WIN32)
#define BF_STB_EXPORT extern __declspec(dllexport)
#else
#define BF_STB_EXPORT extern __attribute__((visibility("default")))
#endif
#define STBIDEF BF_STB_EXPORT
#define STBIWDEF BF_STB_EXPORT
#define STB_IMAGE_IMPLEMENTATION
#define STB_IMAGE_WRITE_IMPLEMENTATION
#include "stb_image.h"
#include "stb_image_write.h"
