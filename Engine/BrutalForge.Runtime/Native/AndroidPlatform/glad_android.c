// Android stand-in for BRUTAL's glad native. Brutal.OpenGl calls gladLoadGLLoader only to check that a context exists,
// then loads every function pointer itself through the same loader (glfwGetProcAddress), so this needs no tables. The
// desktop glad also refuses OpenGL ES version strings, which is the other reason it is not used here.
#include <stddef.h>

#define EXPORT __attribute__((visibility("default")))

typedef void* (*LoadProc)(const char* name);

EXPORT int gladLoadGLLoader(LoadProc load)
{
    // A current context resolves glGetString; without one, loading would hand out unusable pointers.
    return load != NULL && load("glGetString") != NULL;
}

EXPORT int gladLoadGL(void) { return 0; }
