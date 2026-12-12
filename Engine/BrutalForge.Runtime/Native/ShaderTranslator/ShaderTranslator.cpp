// Translates desktop GLSL (as the engine and games write it) into OpenGL ES GLSL (ESSL), so one shader source serves
// desktop OpenGL and OpenGL ES (Android). glslang compiles the GLSL to SPIR-V with OpenGL semantics; SPIRV-Cross writes
// that back out as ESSL. See README.md.
#include <glslang/Include/glslang_c_interface.h>
#include <glslang/Public/resource_limits_c.h>
#include <spirv_cross_c.h>

#include <cstdlib>
#include <cstring>
#include <mutex>
#include <set>
#include <sstream>
#include <string>
#include <vector>

#if defined(_WIN32)
#define BF_EXPORT extern "C" __declspec(dllexport)
#else
#define BF_EXPORT extern "C" __attribute__((visibility("default")))
#endif

namespace
{
char* Copy(const std::string& text)
{
    auto* result = static_cast<char*>(std::malloc(text.size() + 1));
    if (result != nullptr)
        std::memcpy(result, text.c_str(), text.size() + 1);
    return result;
}

char* Fail(char** error, const std::string& message)
{
    if (error != nullptr)
        *error = Copy(message);
    return nullptr;
}

std::set<std::string> SplitLines(const char* text)
{
    std::set<std::string> result;
    if (text == nullptr)
        return result;
    std::istringstream stream(text);
    std::string line;
    while (std::getline(stream, line))
        if (!line.empty())
            result.insert(line);
    return result;
}

bool Kept(spvc_compiler compiler, const spvc_reflected_resource& resource, const std::set<std::string>& keep)
{
    if (resource.name != nullptr && keep.count(resource.name) != 0)
        return true;
    const char* variable = spvc_compiler_get_name(compiler, resource.id);
    if (variable != nullptr && keep.count(variable) != 0)
        return true;
    const char* type = spvc_compiler_get_name(compiler, resource.base_type_id);
    return type != nullptr && keep.count(type) != 0;
}

// glslang has to give every input, output and plain uniform a location (SPIR-V requires one). The desktop source
// matched them by name, so drop each location and binding the source did not write itself.
void DropImplicitDecorations(spvc_compiler compiler, const std::set<std::string>& keep)
{
    spvc_resources resources = nullptr;
    if (spvc_compiler_create_shader_resources(compiler, &resources) != SPVC_SUCCESS)
        return;
    const spvc_resource_type types[] = {
        SPVC_RESOURCE_TYPE_STAGE_INPUT, SPVC_RESOURCE_TYPE_STAGE_OUTPUT, SPVC_RESOURCE_TYPE_GL_PLAIN_UNIFORM,
        SPVC_RESOURCE_TYPE_SAMPLED_IMAGE, SPVC_RESOURCE_TYPE_STORAGE_IMAGE, SPVC_RESOURCE_TYPE_SEPARATE_IMAGE,
        SPVC_RESOURCE_TYPE_SEPARATE_SAMPLERS, SPVC_RESOURCE_TYPE_UNIFORM_BUFFER, SPVC_RESOURCE_TYPE_STORAGE_BUFFER,
        SPVC_RESOURCE_TYPE_ATOMIC_COUNTER,
    };
    for (auto type : types)
    {
        const spvc_reflected_resource* list = nullptr;
        size_t count = 0;
        if (spvc_resources_get_resource_list_for_type(resources, type, &list, &count) != SPVC_SUCCESS)
            continue;
        for (size_t i = 0; i < count; i++)
        {
            if (Kept(compiler, list[i], keep))
                continue;
            spvc_compiler_unset_decoration(compiler, list[i].id, SpvDecorationLocation);
            // Atomic counters must keep their binding; ES has no other way to assign one.
            if (type != SPVC_RESOURCE_TYPE_ATOMIC_COUNTER)
                spvc_compiler_unset_decoration(compiler, list[i].id, SpvDecorationBinding);
            spvc_compiler_unset_decoration(compiler, list[i].id, SpvDecorationDescriptorSet);
        }
    }
}

glslang_stage_t Stage(int stage)
{
    switch (stage)
    {
    case 0: return GLSLANG_STAGE_VERTEX;
    case 1: return GLSLANG_STAGE_FRAGMENT;
    case 2: return GLSLANG_STAGE_COMPUTE;
    case 3: return GLSLANG_STAGE_GEOMETRY;
    case 4: return GLSLANG_STAGE_TESSCONTROL;
    default: return GLSLANG_STAGE_TESSEVALUATION;
    }
}
}

/// Translates one shader stage. stage uses BrutalForge.Runtime.Rendering.ShaderStage (0 vertex, 1 fragment, 2 compute,
/// 3 geometry, 4 tessellation control, 5 tessellation evaluation). esVersion is 300, 310 or 320. keepNames lists, one
/// per line, the declarations (variables, blocks, block instances) whose layout(location/binding) the source wrote.
/// Returns the ESSL source, or NULL with *error set; free both with bf_shader_translator_free.
BF_EXPORT char* bf_shader_translate(const char* source, int stage, int esVersion, const char* keepNames, char** error)
{
    if (error != nullptr)
        *error = nullptr;
    if (source == nullptr)
        return Fail(error, "No shader source.");
    static std::once_flag initialized;
    std::call_once(initialized, [] { glslang_initialize_process(); });

    glslang_input_t input{};
    input.language = GLSLANG_SOURCE_GLSL;
    input.stage = Stage(stage);
    input.client = GLSLANG_CLIENT_OPENGL;
    input.client_version = GLSLANG_TARGET_OPENGL_450;
    input.target_language = GLSLANG_TARGET_SPV;
    input.target_language_version = GLSLANG_TARGET_SPV_1_0;
    input.code = source;
    input.default_version = 430;
    input.default_profile = GLSLANG_CORE_PROFILE;
    input.messages = GLSLANG_MSG_DEFAULT_BIT;
    input.resource = glslang_default_resource();

    std::string spirvError;
    glslang_shader_t* shader = glslang_shader_create(&input);
    glslang_shader_set_options(shader, GLSLANG_SHADER_AUTO_MAP_LOCATIONS);
    if (!glslang_shader_preprocess(shader, &input) || !glslang_shader_parse(shader, &input))
    {
        spirvError = glslang_shader_get_info_log(shader);
        glslang_shader_delete(shader);
        return Fail(error, spirvError);
    }
    glslang_program_t* program = glslang_program_create();
    glslang_program_add_shader(program, shader);
    if (!glslang_program_link(program, GLSLANG_MSG_SPV_RULES_BIT))
    {
        spirvError = glslang_program_get_info_log(program);
        glslang_program_delete(program);
        glslang_shader_delete(shader);
        return Fail(error, spirvError);
    }
    glslang_spv_options_t spvOptions{};
    spvOptions.disable_optimizer = true;
    spvOptions.validate = false;
    glslang_program_SPIRV_generate_with_options(program, input.stage, &spvOptions);
    std::string words(reinterpret_cast<const char*>(glslang_program_SPIRV_get_ptr(program)), glslang_program_SPIRV_get_size(program) * sizeof(unsigned));
    glslang_program_delete(program);
    glslang_shader_delete(shader);

    spvc_context context = nullptr;
    if (spvc_context_create(&context) != SPVC_SUCCESS)
        return Fail(error, "SPIRV-Cross could not start.");
    std::string result;
    std::string failure;
    spvc_parsed_ir ir = nullptr;
    spvc_compiler compiler = nullptr;
    spvc_compiler_options options = nullptr;
    const char* output = nullptr;
    if (spvc_context_parse_spirv(context, reinterpret_cast<const SpvId*>(words.data()), words.size() / sizeof(SpvId), &ir) != SPVC_SUCCESS
        || spvc_context_create_compiler(context, SPVC_BACKEND_GLSL, ir, SPVC_CAPTURE_MODE_TAKE_OWNERSHIP, &compiler) != SPVC_SUCCESS
        || spvc_compiler_create_compiler_options(compiler, &options) != SPVC_SUCCESS)
        failure = spvc_context_get_last_error_string(context);
    else
    {
        spvc_compiler_options_set_uint(options, SPVC_COMPILER_OPTION_GLSL_VERSION, static_cast<unsigned>(esVersion));
        spvc_compiler_options_set_bool(options, SPVC_COMPILER_OPTION_GLSL_ES, SPVC_TRUE);
        spvc_compiler_options_set_bool(options, SPVC_COMPILER_OPTION_GLSL_ES_DEFAULT_FLOAT_PRECISION_HIGHP, SPVC_TRUE);
        spvc_compiler_options_set_bool(options, SPVC_COMPILER_OPTION_GLSL_ES_DEFAULT_INT_PRECISION_HIGHP, SPVC_TRUE);
        spvc_compiler_options_set_bool(options, SPVC_COMPILER_OPTION_GLSL_ENABLE_420PACK_EXTENSION, SPVC_FALSE);
        spvc_compiler_install_compiler_options(compiler, options);
        DropImplicitDecorations(compiler, SplitLines(keepNames));
        if (spvc_compiler_compile(compiler, &output) != SPVC_SUCCESS)
            failure = spvc_context_get_last_error_string(context);
        else
            result = output;
    }
    spvc_context_destroy(context);
    if (!failure.empty())
        return Fail(error, failure);
    return Copy(result);
}

BF_EXPORT void bf_shader_translator_free(void* memory) { std::free(memory); }

/// Compiles the stages of one program (desktop GLSL, as the engine writes it) to SPIR-V for Vulkan, under Vulkan's
/// relaxed GLSL rules (GL_EXT_vulkan_glsl_relaxed): loose uniforms go into one default uniform block (descriptor set
/// 1, binding 0), samplers and blocks without a binding get one, gl_VertexID/gl_InstanceID keep their OpenGL meaning,
/// and the stages are linked together so their inputs and outputs get matching locations. stages uses the same numbers
/// as bf_shader_translate. On success returns 1 and sets spirv[i] (free with bf_shader_translator_free) and words[i]
/// (its length in 32-bit words) for each stage; on failure returns 0 with *error set.
BF_EXPORT int bf_shader_compile_vulkan(int count, const char* const* sources, const int* stages, unsigned** spirv, int* words, char** error)
{
    if (error != nullptr)
        *error = nullptr;
    if (count <= 0 || sources == nullptr || stages == nullptr || spirv == nullptr || words == nullptr)
    {
        Fail(error, "No shader stages.");
        return 0;
    }
    static std::once_flag initialized;
    std::call_once(initialized, [] { glslang_initialize_process(); });

    std::vector<glslang_shader_t*> shaders;
    std::vector<glslang_input_t> inputs(count);
    auto cleanup = [&](glslang_program_t* program)
    {
        if (program != nullptr)
            glslang_program_delete(program);
        for (auto* shader : shaders)
            glslang_shader_delete(shader);
    };
    const auto messages = static_cast<glslang_messages_t>(GLSLANG_MSG_SPV_RULES_BIT | GLSLANG_MSG_VULKAN_RULES_BIT);
    for (int i = 0; i < count; i++)
    {
        glslang_input_t& input = inputs[i];
        input = {};
        input.language = GLSLANG_SOURCE_GLSL;
        input.stage = Stage(stages[i]);
        input.client = GLSLANG_CLIENT_VULKAN;
        input.client_version = GLSLANG_TARGET_VULKAN_1_1;
        input.target_language = GLSLANG_TARGET_SPV;
        input.target_language_version = GLSLANG_TARGET_SPV_1_3;
        input.code = sources[i];
        input.default_version = 450;
        input.default_profile = GLSLANG_CORE_PROFILE;
        input.messages = messages;
        input.resource = glslang_default_resource();
        glslang_shader_t* shader = glslang_shader_create(&input);
        shaders.push_back(shader);
        glslang_shader_set_options(shader, GLSLANG_SHADER_AUTO_MAP_BINDINGS | GLSLANG_SHADER_AUTO_MAP_LOCATIONS | GLSLANG_SHADER_VULKAN_RULES_RELAXED);
        glslang_shader_set_default_uniform_block_set_and_binding(shader, 1, 0);
        if (!glslang_shader_preprocess(shader, &input) || !glslang_shader_parse(shader, &input))
        {
            std::string log = std::string("stage ") + std::to_string(stages[i]) + ": " + glslang_shader_get_info_log(shader);
            cleanup(nullptr);
            Fail(error, log);
            return 0;
        }
    }
    glslang_program_t* program = glslang_program_create();
    for (auto* shader : shaders)
        glslang_program_add_shader(program, shader);
    if (!glslang_program_link(program, messages) || !glslang_program_map_io(program))
    {
        std::string log = glslang_program_get_info_log(program);
        cleanup(program);
        Fail(error, log.empty() ? "The stages did not link." : log);
        return 0;
    }
    for (int i = 0; i < count; i++)
    {
        glslang_spv_options_t options{};
        options.disable_optimizer = true;
        options.validate = false;
        glslang_program_SPIRV_generate_with_options(program, inputs[i].stage, &options);
        const size_t size = glslang_program_SPIRV_get_size(program);
        auto* copy = static_cast<unsigned*>(std::malloc(size * sizeof(unsigned)));
        if (copy == nullptr)
        {
            for (int j = 0; j < i; j++)
                std::free(spirv[j]);
            cleanup(program);
            Fail(error, "Out of memory.");
            return 0;
        }
        glslang_program_SPIRV_get(program, copy);
        spirv[i] = copy;
        words[i] = static_cast<int>(size);
    }
    cleanup(program);
    return 1;
}

#if defined(BF_SHADER_HLSL)
/// Writes one stage's SPIR-V (from bf_shader_compile_vulkan, its bindings already rewritten by the engine) as HLSL for
/// Direct3D 12. shaderModel is 60 for Shader Model 6.0 and so on. With flipVertexY the vertex stage negates
/// gl_Position.y, so images keep OpenGL's bottom-first rows as on Vulkan. Each binding N becomes register N of its kind
/// (b, t, u, and s for a combined sampler's sampler) in space 0; gl_NumWorkGroups becomes the cbuffer
/// SPIRV_Cross_NumWorkgroups and gl_BaseVertex/gl_BaseInstance the cbuffer SPIRV_Cross_VertexInfo, which the engine
/// places itself. Returns the HLSL, or NULL with *error set; free both with bf_shader_translator_free.
BF_EXPORT char* bf_shader_spirv_to_hlsl(const unsigned* spirv, int words, int shaderModel, int flipVertexY, char** error)
{
    if (error != nullptr)
        *error = nullptr;
    if (spirv == nullptr || words <= 0)
        return Fail(error, "No SPIR-V.");
    spvc_context context = nullptr;
    if (spvc_context_create(&context) != SPVC_SUCCESS)
        return Fail(error, "SPIRV-Cross could not start.");
    std::string result;
    std::string failure;
    spvc_parsed_ir ir = nullptr;
    spvc_compiler compiler = nullptr;
    spvc_compiler_options options = nullptr;
    const char* output = nullptr;
    if (spvc_context_parse_spirv(context, reinterpret_cast<const SpvId*>(spirv), static_cast<size_t>(words), &ir) != SPVC_SUCCESS
        || spvc_context_create_compiler(context, SPVC_BACKEND_HLSL, ir, SPVC_CAPTURE_MODE_TAKE_OWNERSHIP, &compiler) != SPVC_SUCCESS
        || spvc_compiler_create_compiler_options(compiler, &options) != SPVC_SUCCESS)
        failure = spvc_context_get_last_error_string(context);
    else
    {
        spvc_compiler_options_set_uint(options, SPVC_COMPILER_OPTION_HLSL_SHADER_MODEL, static_cast<unsigned>(shaderModel));
        spvc_compiler_options_set_bool(options, SPVC_COMPILER_OPTION_FLIP_VERTEX_Y, flipVertexY != 0 ? SPVC_TRUE : SPVC_FALSE);
        spvc_compiler_options_set_bool(options, SPVC_COMPILER_OPTION_HLSL_POINT_SIZE_COMPAT, SPVC_TRUE);
        spvc_compiler_options_set_bool(options, SPVC_COMPILER_OPTION_HLSL_POINT_COORD_COMPAT, SPVC_TRUE);
        spvc_compiler_options_set_bool(options, SPVC_COMPILER_OPTION_HLSL_SUPPORT_NONZERO_BASE_VERTEX_BASE_INSTANCE, SPVC_TRUE);
        // Storage buffers are always UAVs, so a block shared by stages that read and write it has one register kind.
        spvc_compiler_options_set_bool(options, SPVC_COMPILER_OPTION_HLSL_FORCE_STORAGE_BUFFER_AS_UAV, SPVC_TRUE);
        spvc_compiler_install_compiler_options(compiler, options);
        spvc_compiler_hlsl_remap_num_workgroups_builtin(compiler);
        if (spvc_compiler_compile(compiler, &output) != SPVC_SUCCESS)
            failure = spvc_context_get_last_error_string(context);
        else
            result = output;
    }
    spvc_context_destroy(context);
    if (!failure.empty())
        return Fail(error, failure);
    return Copy(result);
}
#endif
