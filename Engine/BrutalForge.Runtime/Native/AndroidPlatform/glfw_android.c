// BrutalForge Android platform backend: implements the GLFW 3.4 API (plus the BRUTAL fork's scroll-detail and trackpad
// callbacks) on ANativeWindow + EGL + OpenGL ES, so Brutal.Glfw and every engine and game caller of GlfwWindow run
// unchanged on Android. Desktop builds keep the real GLFW; this library ships as libglfw.so for android-* only.
//
// Threads: the game runs GLFW calls on its own thread (the GLES thread). The Android activity (BrutalForge.Android)
// calls the bf_android_* functions from the UI thread to hand over the surface, input and lifecycle; they only queue
// work, which glfwPollEvents and glfwSwapBuffers apply on the game thread.

#define GLFW_INCLUDE_NONE
#include <GLFW/glfw3.h>

#include <EGL/egl.h>
#include <EGL/eglext.h>
#include <GLES3/gl32.h>
#include <android/native_window.h>
#include <dlfcn.h>
#include <math.h>
#include <pthread.h>
#include <stdint.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>

#define EXPORT __attribute__((visibility("default")))

// ---- BRUTAL fork extensions -------------------------------------------------------------------------------------
typedef void (*GLFWscrolldetailfun)(GLFWwindow*, double, double, int);
typedef void (*GLFWtrackpadzoomfun)(GLFWwindow*, double);
typedef void (*GLFWtrackpadrotatefun)(GLFWwindow*, double);

// ---- State --------------------------------------------------------------------------------------------------------
enum { EVENT_KEY, EVENT_CHAR, EVENT_TOUCH, EVENT_MOUSE_BUTTON, EVENT_MOUSE_MOVE, EVENT_SCROLL, EVENT_FOCUS, EVENT_CLOSE };
typedef struct { int type, a, b, c, d; double x, y; } Event;

#define EVENT_CAPACITY 1024
#define TOUCH_CAPACITY 10
#define JOYSTICK_CAPACITY 4

typedef struct { int id, phase; float x, y; } Touch; // phase: 0 began, 1 moved, 2 stationary, 3 ended, 4 cancelled, 5 tapped (began and ended)

typedef struct
{
    int present;
    char name[128];
    unsigned char buttons[15];
    float axes[6];
} Gamepad;

struct GLFWwindow
{
    char* title;
    int shouldClose, focused, iconified, visible;
    int width, height;
    int cursorMode;
    double cursorX, cursorY;      // what glfwGetCursorPos reports (virtual position while the cursor is disabled)
    double touchX, touchY;        // last primary touch position
    int primaryTouch;             // pointer id driving the emulated mouse, or -1
    char keys[GLFW_KEY_LAST + 1];
    char mouseButtons[GLFW_MOUSE_BUTTON_LAST + 1];
    void* userPointer;
    GLFWwindowposfun posCallback;
    GLFWwindowsizefun sizeCallback;
    GLFWwindowclosefun closeCallback;
    GLFWwindowrefreshfun refreshCallback;
    GLFWwindowfocusfun focusCallback;
    GLFWwindowiconifyfun iconifyCallback;
    GLFWwindowmaximizefun maximizeCallback;
    GLFWframebuffersizefun framebufferSizeCallback;
    GLFWwindowcontentscalefun contentScaleCallback;
    GLFWkeyfun keyCallback;
    GLFWcharfun charCallback;
    GLFWcharmodsfun charModsCallback;
    GLFWmousebuttonfun mouseButtonCallback;
    GLFWcursorposfun cursorPosCallback;
    GLFWcursorenterfun cursorEnterCallback;
    GLFWscrollfun scrollCallback;
    GLFWscrolldetailfun scrollDetailCallback;
    GLFWtrackpadzoomfun trackpadZoomCallback;
    GLFWtrackpadrotatefun trackpadRotateCallback;
    GLFWdropfun dropCallback;
    EGLSurface surface;
    int noApi;        // made with GLFW_CLIENT_API = GLFW_NO_API: drawn with Vulkan, no EGL surface
    int hasSurface;   // noApi windows: the activity's surface is there
};

struct GLFWcursor { int shape; };
struct GLFWmonitor { int unused; };

static pthread_mutex_t lock = PTHREAD_MUTEX_INITIALIZER;
static pthread_cond_t windowChanged = PTHREAD_COND_INITIALIZER;
static pthread_cond_t windowReleased = PTHREAD_COND_INITIALIZER; // the game thread finished applying a surface change
static ANativeWindow* nativeWindow;       // set by the activity; guarded by lock
static int nativeWindowGeneration;        // bumps on every surface change; guarded by lock
static float contentScale = 1.0f;         // guarded by lock
static Event events[EVENT_CAPACITY];      // ring buffer; guarded by lock
static int eventHead, eventCount;
static Touch touches[TOUCH_CAPACITY];     // current touches; guarded by lock
static int touchCount;
static Gamepad gamepads[JOYSTICK_CAPACITY]; // guarded by lock
static int gamepadsChanged[JOYSTICK_CAPACITY];
static int closeRequested, focusPending = -1;

static int initialized;
static struct GLFWmonitor monitor;
static struct GLFWmonitor* monitors[1] = { &monitor };
static GLFWvidmode videoMode;
static GLFWwindow* mainWindow;             // Android has one window
static int appliedGeneration = -1;
static int finishedGeneration = -1;        // last surface change the game thread finished applying; guarded by lock
static pthread_t gameThread;               // made the window; applies surface changes
static EGLDisplay display = EGL_NO_DISPLAY;
static EGLConfig config;
static EGLContext context = EGL_NO_CONTEXT;
static EGLSurface placeholderSurface = EGL_NO_SURFACE; // 1x1 pbuffer that keeps the context current while paused
static int swapInterval = 1;
static int lastError;
static char errorText[256];
static GLFWerrorfun errorCallback;
static GLFWjoystickfun joystickCallback;
static GLFWmonitorfun monitorCallback;
static char* clipboard;
static double timeBase;
static void* glesLibrary;
static int hintContextMajor = 3, hintContextMinor = 2;
static int hintNoApi;

static void SetError(int code, const char* text)
{
    lastError = code;
    strncpy(errorText, text, sizeof errorText - 1);
    if (errorCallback != NULL)
        errorCallback(code, text);
}

static double Now(void)
{
    struct timespec ts;
    clock_gettime(CLOCK_MONOTONIC, &ts);
    return (double)ts.tv_sec + (double)ts.tv_nsec * 1e-9;
}

// ---- Calls from the Android activity (UI thread) -----------------------------------------------------------------

static void Push(Event event)
{
    pthread_mutex_lock(&lock);
    if (eventCount < EVENT_CAPACITY)
    {
        events[(eventHead + eventCount) % EVENT_CAPACITY] = event;
        eventCount++;
    }
    pthread_mutex_unlock(&lock);
}

/// Hands over the activity's surface (null when it is destroyed). The window reference is acquired here.
EXPORT void bf_android_set_window(ANativeWindow* window, float scale)
{
    pthread_mutex_lock(&lock);
    if (window != NULL)
        ANativeWindow_acquire(window);
    if (nativeWindow != NULL)
        ANativeWindow_release(nativeWindow);
    nativeWindow = window;
    if (scale > 0)
        contentScale = scale;
    int generation = ++nativeWindowGeneration;
    pthread_cond_broadcast(&windowChanged);
    // Android may free the surface's buffers as soon as surfaceDestroyed returns: wait until the game thread has stopped
    // drawing into it (it applies the change when the frame ends). Bounded, so a frame stuck loading cannot freeze the app.
    if (window == NULL && mainWindow != NULL && !pthread_equal(pthread_self(), gameThread))
    {
        struct timespec deadline;
        clock_gettime(CLOCK_REALTIME, &deadline);
        deadline.tv_sec += 2;
        while (finishedGeneration < generation && !closeRequested)
            if (pthread_cond_timedwait(&windowReleased, &lock, &deadline) != 0)
                break;
    }
    pthread_mutex_unlock(&lock);
}

/// The surface changed size without being replaced.
EXPORT void bf_android_window_resized(void)
{
    pthread_mutex_lock(&lock);
    nativeWindowGeneration++;
    pthread_cond_broadcast(&windowChanged);
    pthread_mutex_unlock(&lock);
}

EXPORT void bf_android_push_key(int key, int scancode, int action, int mods) { Push((Event){ EVENT_KEY, key, scancode, action, mods, 0, 0 }); }
EXPORT void bf_android_push_char(unsigned int codepoint, int mods) { Push((Event){ EVENT_CHAR, (int)codepoint, mods, 0, 0, 0, 0 }); }
EXPORT void bf_android_push_mouse_button(int button, int action, int mods) { Push((Event){ EVENT_MOUSE_BUTTON, button, action, mods, 0, 0, 0 }); }
EXPORT void bf_android_push_mouse_move(double x, double y) { Push((Event){ EVENT_MOUSE_MOVE, 0, 0, 0, 0, x, y }); }
EXPORT void bf_android_push_scroll(double x, double y) { Push((Event){ EVENT_SCROLL, 0, 0, 0, 0, x, y }); }
EXPORT void bf_android_set_focus(int focused)
{
    pthread_mutex_lock(&lock);
    focusPending = focused != 0;
    pthread_cond_broadcast(&windowChanged);
    pthread_mutex_unlock(&lock);
}
EXPORT void bf_android_request_close(void)
{
    pthread_mutex_lock(&lock);
    closeRequested = 1;
    pthread_cond_broadcast(&windowChanged);
    pthread_mutex_unlock(&lock);
}

/// A touch pointer changed. action: 0 down, 1 move, 2 up, 3 cancel. Positions are in surface pixels.
EXPORT void bf_android_push_touch(int pointerId, int action, float x, float y)
{
    pthread_mutex_lock(&lock);
    int index = -1;
    for (int i = 0; i < touchCount; i++)
        if (touches[i].id == pointerId)
            index = i;
    if (action == 0 && index < 0 && touchCount < TOUCH_CAPACITY)
    {
        index = touchCount++;
        touches[index].id = pointerId;
    }
    if (index >= 0)
    {
        touches[index].x = x;
        touches[index].y = y;
        // A move before the game read the touch keeps it "began", so the start of a drag is never lost.
        int phase = action == 0 ? 0 : action == 1 ? 1 : action == 2 ? 3 : 4;
        // A release before the game read the touch becomes 5: began and ended (a quick tap), reported once.
        if (touches[index].phase == 0 && phase == 1)
            phase = 0;
        else if (touches[index].phase == 0 && phase == 3)
            phase = 5;
        touches[index].phase = phase;
    }
    pthread_mutex_unlock(&lock);
    Push((Event){ EVENT_TOUCH, pointerId, action, 0, 0, x, y });
}

// 1: the first finger also drives the mouse (menus, mouse look); 0: touches are only read through bf_android_get_touches
// (on-screen controls). Read and written on the game thread.
static int touchMouse = 1;

/// Turns the first finger's mouse emulation on or off. Turning it off releases a held emulated left button.
EXPORT void bf_android_set_touch_mouse(int enabled)
{
    touchMouse = enabled != 0;
}

/// Copies the current touches (id, phase, x, y) into touchesOut and returns how many there are. Ended and cancelled
/// touches are reported once, then dropped; touches that did not move since the last call read as stationary.
EXPORT int bf_android_get_touches(Touch* touchesOut, int capacity)
{
    pthread_mutex_lock(&lock);
    int count = touchCount < capacity ? touchCount : capacity;
    memcpy(touchesOut, touches, (size_t)count * sizeof(Touch));
    int kept = 0;
    for (int i = 0; i < touchCount; i++)
    {
        if (touches[i].phase >= 3)
            continue;
        touches[i].phase = 2;
        touches[kept++] = touches[i];
    }
    touchCount = kept;
    pthread_mutex_unlock(&lock);
    return count;
}

/// Sets a gamepad's state in GLFW's standard layout (15 buttons, 6 axes with triggers in [-1, 1]).
EXPORT void bf_android_set_gamepad(int joystick, int present, const char* name, const unsigned char* buttons, const float* axes)
{
    if (joystick < 0 || joystick >= JOYSTICK_CAPACITY)
        return;
    pthread_mutex_lock(&lock);
    Gamepad* pad = &gamepads[joystick];
    if (pad->present != (present != 0))
        gamepadsChanged[joystick] = 1;
    pad->present = present != 0;
    if (name != NULL)
        strncpy(pad->name, name, sizeof pad->name - 1);
    if (buttons != NULL)
        memcpy(pad->buttons, buttons, sizeof pad->buttons);
    if (axes != NULL)
        memcpy(pad->axes, axes, sizeof pad->axes);
    pthread_mutex_unlock(&lock);
}

// ---- EGL ------------------------------------------------------------------------------------------------------------

static int CreateContext(void)
{
    display = eglGetDisplay(EGL_DEFAULT_DISPLAY);
    if (display == EGL_NO_DISPLAY || !eglInitialize(display, NULL, NULL))
        return 0;
    const EGLint attributes[] = {
        EGL_RENDERABLE_TYPE, EGL_OPENGL_ES3_BIT, EGL_SURFACE_TYPE, EGL_WINDOW_BIT | EGL_PBUFFER_BIT,
        EGL_RED_SIZE, 8, EGL_GREEN_SIZE, 8, EGL_BLUE_SIZE, 8, EGL_ALPHA_SIZE, 8, EGL_DEPTH_SIZE, 24, EGL_STENCIL_SIZE, 8, EGL_NONE };
    EGLint count = 0;
    if (!eglChooseConfig(display, attributes, &config, 1, &count) || count == 0)
        return 0;
    // The newest ES the device offers: 3.2, then 3.1 (compute), then 3.0.
    const int versions[][2] = { { 3, 2 }, { 3, 1 }, { 3, 0 } };
    for (int i = 0; i < 3 && context == EGL_NO_CONTEXT; i++)
    {
        const EGLint contextAttributes[] = { EGL_CONTEXT_MAJOR_VERSION, versions[i][0], EGL_CONTEXT_MINOR_VERSION, versions[i][1], EGL_NONE };
        context = eglCreateContext(display, config, EGL_NO_CONTEXT, contextAttributes);
    }
    if (context == EGL_NO_CONTEXT)
        return 0;
    const EGLint pbuffer[] = { EGL_WIDTH, 1, EGL_HEIGHT, 1, EGL_NONE };
    placeholderSurface = eglCreatePbufferSurface(display, config, pbuffer);
    return 1;
}

static void UpdateSize(GLFWwindow* window, int width, int height)
{
    if (width == window->width && height == window->height)
        return;
    window->width = width;
    window->height = height;
    videoMode.width = width;
    videoMode.height = height;
    if (window->sizeCallback != NULL)
        window->sizeCallback(window, width, height);
    if (window->framebufferSizeCallback != NULL)
        window->framebufferSizeCallback(window, width, height);
}

// Brings the EGL surface in line with the activity's surface. Called on the game thread with lock held.
static void ApplyWindowLocked(GLFWwindow* window)
{
    if (appliedGeneration == nativeWindowGeneration)
        return;
    int generation = appliedGeneration = nativeWindowGeneration;
    ANativeWindow* target = nativeWindow;
    if (window->noApi)
    {
        // Vulkan makes its own surface from the window (glfwCreateWindowSurface) and recreates it when
        // bf_android_surface_generation changes.
        window->hasSurface = target != NULL;
        if (target != NULL)
        {
            pthread_mutex_unlock(&lock);
            UpdateSize(window, ANativeWindow_getWidth(target), ANativeWindow_getHeight(target));
            pthread_mutex_lock(&lock);
        }
        if (!window->hasSurface != window->iconified)
        {
            window->iconified = !window->hasSurface;
            if (window->iconifyCallback != NULL)
                window->iconifyCallback(window, window->iconified);
        }
        finishedGeneration = generation;
        pthread_cond_broadcast(&windowReleased);
        return;
    }
    if (target != NULL)
        ANativeWindow_acquire(target);
    pthread_mutex_unlock(&lock);
    if (window->surface != EGL_NO_SURFACE)
    {
        eglMakeCurrent(display, placeholderSurface, placeholderSurface, context);
        eglDestroySurface(display, window->surface);
        window->surface = EGL_NO_SURFACE;
    }
    if (target != NULL)
    {
        window->surface = eglCreateWindowSurface(display, config, target, NULL);
        if (window->surface != EGL_NO_SURFACE)
        {
            eglMakeCurrent(display, window->surface, window->surface, context);
            eglSwapInterval(display, swapInterval);
            UpdateSize(window, ANativeWindow_getWidth(target), ANativeWindow_getHeight(target));
        }
        ANativeWindow_release(target);
    }
    int iconified = window->surface == EGL_NO_SURFACE;
    if (iconified != window->iconified)
    {
        window->iconified = iconified;
        if (window->iconifyCallback != NULL)
            window->iconifyCallback(window, iconified);
    }
    pthread_mutex_lock(&lock);
    finishedGeneration = generation;
    pthread_cond_broadcast(&windowReleased);
}

// ---- Initialization -------------------------------------------------------------------------------------------------

EXPORT int glfwInit(void)
{
    if (initialized)
        return GLFW_TRUE;
    timeBase = Now();
    glesLibrary = dlopen("libGLESv3.so", RTLD_NOW | RTLD_LOCAL);
    if (glesLibrary == NULL)
        glesLibrary = dlopen("libGLESv2.so", RTLD_NOW | RTLD_LOCAL);
    videoMode = (GLFWvidmode){ 0, 0, 8, 8, 8, 60 };
    initialized = 1;
    return GLFW_TRUE;
}

EXPORT void glfwTerminate(void)
{
    if (mainWindow != NULL)
        glfwDestroyWindow(mainWindow);
    if (display != EGL_NO_DISPLAY)
    {
        eglMakeCurrent(display, EGL_NO_SURFACE, EGL_NO_SURFACE, EGL_NO_CONTEXT);
        if (placeholderSurface != EGL_NO_SURFACE)
            eglDestroySurface(display, placeholderSurface);
        if (context != EGL_NO_CONTEXT)
            eglDestroyContext(display, context);
        eglTerminate(display);
    }
    display = EGL_NO_DISPLAY;
    context = EGL_NO_CONTEXT;
    placeholderSurface = EGL_NO_SURFACE;
    initialized = 0;
}

EXPORT void glfwInitHint(int hint, int value) { (void)hint; (void)value; }
EXPORT void glfwInitAllocator(const GLFWallocator* allocator) { (void)allocator; }
EXPORT void glfwGetVersion(int* major, int* minor, int* rev) { if (major) *major = 3; if (minor) *minor = 4; if (rev) *rev = 0; }
EXPORT const char* glfwGetVersionString(void) { return "3.4.0 BrutalForge Android EGL"; }
EXPORT int glfwGetError(const char** description)
{
    int code = lastError;
    if (description != NULL)
        *description = code != GLFW_NO_ERROR ? errorText : NULL;
    lastError = GLFW_NO_ERROR;
    return code;
}
EXPORT GLFWerrorfun glfwSetErrorCallback(GLFWerrorfun callback) { GLFWerrorfun previous = errorCallback; errorCallback = callback; return previous; }
EXPORT int glfwGetPlatform(void) { return GLFW_ANY_PLATFORM; }
EXPORT int glfwPlatformSupported(int platform) { return platform == GLFW_ANY_PLATFORM; }

// ---- Monitors: one, the device screen --------------------------------------------------------------------------------

EXPORT GLFWmonitor** glfwGetMonitors(int* count) { if (count) *count = 1; return monitors; }
EXPORT GLFWmonitor* glfwGetPrimaryMonitor(void) { return &monitor; }
EXPORT void glfwGetMonitorPos(GLFWmonitor* m, int* x, int* y) { (void)m; if (x) *x = 0; if (y) *y = 0; }
EXPORT void glfwGetMonitorWorkarea(GLFWmonitor* m, int* x, int* y, int* w, int* h)
{
    (void)m;
    if (x) *x = 0;
    if (y) *y = 0;
    if (w) *w = videoMode.width;
    if (h) *h = videoMode.height;
}
EXPORT void glfwGetMonitorPhysicalSize(GLFWmonitor* m, int* w, int* h) { (void)m; if (w) *w = 0; if (h) *h = 0; }
EXPORT void glfwGetMonitorContentScale(GLFWmonitor* m, float* x, float* y)
{
    (void)m;
    pthread_mutex_lock(&lock);
    if (x) *x = contentScale;
    if (y) *y = contentScale;
    pthread_mutex_unlock(&lock);
}
EXPORT const char* glfwGetMonitorName(GLFWmonitor* m) { (void)m; return "Screen"; }
static void* monitorUser;
EXPORT void glfwSetMonitorUserPointer(GLFWmonitor* m, void* p) { (void)m; monitorUser = p; }
EXPORT void* glfwGetMonitorUserPointer(GLFWmonitor* m) { (void)m; return monitorUser; }
EXPORT GLFWmonitorfun glfwSetMonitorCallback(GLFWmonitorfun callback) { GLFWmonitorfun previous = monitorCallback; monitorCallback = callback; return previous; }
EXPORT const GLFWvidmode* glfwGetVideoModes(GLFWmonitor* m, int* count) { (void)m; if (count) *count = 1; return &videoMode; }
EXPORT const GLFWvidmode* glfwGetVideoMode(GLFWmonitor* m) { (void)m; return &videoMode; }
EXPORT void glfwSetGamma(GLFWmonitor* m, float gamma) { (void)m; (void)gamma; }
EXPORT const GLFWgammaramp* glfwGetGammaRamp(GLFWmonitor* m) { (void)m; return NULL; }
EXPORT void glfwSetGammaRamp(GLFWmonitor* m, const GLFWgammaramp* ramp) { (void)m; (void)ramp; }

// ---- Windows ----------------------------------------------------------------------------------------------------------

EXPORT void glfwDefaultWindowHints(void) { hintContextMajor = 3; hintContextMinor = 2; hintNoApi = 0; }
// Desktop context hints (core profile, 4.x) do not apply: the context is always the newest OpenGL ES 3.x. GLFW_NO_API
// makes a window for Vulkan instead (no EGL at all).
EXPORT void glfwWindowHint(int hint, int value)
{
    if (hint == GLFW_CLIENT_API)
        hintNoApi = value == GLFW_NO_API;
}
EXPORT void glfwWindowHintString(int hint, const char* value) { (void)hint; (void)value; }

/// Creates the single window. Blocks until the activity has a surface, so call it on the game thread.
EXPORT GLFWwindow* glfwCreateWindow(int width, int height, const char* title, GLFWmonitor* m, GLFWwindow* share)
{
    (void)width; (void)height; (void)m; (void)share;
    if (!initialized)
    {
        SetError(GLFW_NOT_INITIALIZED, "glfwInit has not been called.");
        return NULL;
    }
    if (mainWindow != NULL)
    {
        SetError(GLFW_PLATFORM_ERROR, "Android supports one window.");
        return NULL;
    }
    if (!hintNoApi && context == EGL_NO_CONTEXT && !CreateContext())
    {
        SetError(GLFW_API_UNAVAILABLE, "No OpenGL ES 3 context is available.");
        return NULL;
    }
    GLFWwindow* window = calloc(1, sizeof(GLFWwindow));
    window->title = strdup(title != NULL ? title : "");
    window->focused = 1;
    window->visible = 1;
    window->cursorMode = GLFW_CURSOR_NORMAL;
    window->primaryTouch = -1;
    window->surface = EGL_NO_SURFACE;
    window->noApi = hintNoApi;
    if (!window->noApi)
        eglMakeCurrent(display, placeholderSurface, placeholderSurface, context);
    pthread_mutex_lock(&lock);
    while (nativeWindow == NULL && !closeRequested)
        pthread_cond_wait(&windowChanged, &lock);
    gameThread = pthread_self();
    ApplyWindowLocked(window);
    mainWindow = window;
    pthread_mutex_unlock(&lock);
    return window;
}

EXPORT void glfwDestroyWindow(GLFWwindow* window)
{
    if (window == NULL)
        return;
    if (display != EGL_NO_DISPLAY && !window->noApi)
    {
        // As on desktop, the context belongs to the window: its objects go with it, and the next window (perhaps drawn
        // with Vulkan after a backend switch) starts clean.
        eglMakeCurrent(display, EGL_NO_SURFACE, EGL_NO_SURFACE, EGL_NO_CONTEXT);
        if (window->surface != EGL_NO_SURFACE)
            eglDestroySurface(display, window->surface);
        if (placeholderSurface != EGL_NO_SURFACE)
            eglDestroySurface(display, placeholderSurface);
        if (context != EGL_NO_CONTEXT)
            eglDestroyContext(display, context);
        placeholderSurface = EGL_NO_SURFACE;
        context = EGL_NO_CONTEXT;
    }
    if (window == mainWindow)
    {
        mainWindow = NULL;
        appliedGeneration = -1;
    }
    free(window->title);
    free(window);
}

EXPORT int glfwWindowShouldClose(GLFWwindow* window) { return window->shouldClose; }
EXPORT void glfwSetWindowShouldClose(GLFWwindow* window, int value) { window->shouldClose = value; }
EXPORT const char* glfwGetWindowTitle(GLFWwindow* window) { return window->title; }
EXPORT void glfwSetWindowTitle(GLFWwindow* window, const char* title) { free(window->title); window->title = strdup(title != NULL ? title : ""); }
EXPORT void glfwSetWindowIcon(GLFWwindow* window, int count, const GLFWimage* images) { (void)window; (void)count; (void)images; }
EXPORT void glfwGetWindowPos(GLFWwindow* window, int* x, int* y) { (void)window; if (x) *x = 0; if (y) *y = 0; }
EXPORT void glfwSetWindowPos(GLFWwindow* window, int x, int y) { (void)window; (void)x; (void)y; }
EXPORT void glfwGetWindowSize(GLFWwindow* window, int* w, int* h) { if (w) *w = window->width; if (h) *h = window->height; }
EXPORT void glfwSetWindowSizeLimits(GLFWwindow* window, int a, int b, int c, int d) { (void)window; (void)a; (void)b; (void)c; (void)d; }
EXPORT void glfwSetWindowAspectRatio(GLFWwindow* window, int n, int d) { (void)window; (void)n; (void)d; }
EXPORT void glfwSetWindowSize(GLFWwindow* window, int w, int h) { (void)window; (void)w; (void)h; } // the surface decides
EXPORT void glfwGetFramebufferSize(GLFWwindow* window, int* w, int* h) { glfwGetWindowSize(window, w, h); }
EXPORT void glfwGetWindowFrameSize(GLFWwindow* window, int* l, int* t, int* r, int* b) { (void)window; if (l) *l = 0; if (t) *t = 0; if (r) *r = 0; if (b) *b = 0; }
// Window coordinates are framebuffer pixels, so the window itself is unscaled; the monitor reports the density.
EXPORT void glfwGetWindowContentScale(GLFWwindow* window, float* x, float* y) { (void)window; glfwGetMonitorContentScale(&monitor, x, y); }
EXPORT float glfwGetWindowOpacity(GLFWwindow* window) { (void)window; return 1.0f; }
EXPORT void glfwSetWindowOpacity(GLFWwindow* window, float opacity) { (void)window; (void)opacity; }
EXPORT void glfwIconifyWindow(GLFWwindow* window) { (void)window; }
EXPORT void glfwRestoreWindow(GLFWwindow* window) { (void)window; }
EXPORT void glfwMaximizeWindow(GLFWwindow* window) { (void)window; }
EXPORT void glfwShowWindow(GLFWwindow* window) { window->visible = 1; }
EXPORT void glfwHideWindow(GLFWwindow* window) { (void)window; } // an activity's surface is always shown
EXPORT void glfwFocusWindow(GLFWwindow* window) { (void)window; }
EXPORT void glfwRequestWindowAttention(GLFWwindow* window) { (void)window; }
EXPORT GLFWmonitor* glfwGetWindowMonitor(GLFWwindow* window) { (void)window; return &monitor; } // always full screen
EXPORT void glfwSetWindowMonitor(GLFWwindow* window, GLFWmonitor* m, int x, int y, int w, int h, int rate) { (void)window; (void)m; (void)x; (void)y; (void)w; (void)h; (void)rate; }
EXPORT int glfwGetWindowAttrib(GLFWwindow* window, int attrib)
{
    switch (attrib)
    {
        case GLFW_FOCUSED: return window->focused;
        case GLFW_ICONIFIED: return window->iconified;
        case GLFW_VISIBLE: return window->visible;
        case GLFW_MAXIMIZED: return GLFW_TRUE;
        case GLFW_HOVERED: return window->primaryTouch >= 0;
        case GLFW_RESIZABLE: case GLFW_DECORATED: case GLFW_FLOATING: case GLFW_TRANSPARENT_FRAMEBUFFER: return GLFW_FALSE;
        case GLFW_CLIENT_API: return GLFW_OPENGL_ES_API;
        case GLFW_CONTEXT_VERSION_MAJOR: return 3;
        case GLFW_CONTEXT_VERSION_MINOR: return hintContextMinor;
        default: return 0;
    }
}
EXPORT void glfwSetWindowAttrib(GLFWwindow* window, int attrib, int value) { (void)window; (void)attrib; (void)value; }
EXPORT void glfwSetWindowUserPointer(GLFWwindow* window, void* pointer) { window->userPointer = pointer; }
EXPORT void* glfwGetWindowUserPointer(GLFWwindow* window) { return window->userPointer; }

#define CALLBACK_SETTER(Name, Type, field) \
    EXPORT Type Name(GLFWwindow* window, Type callback) { Type previous = window->field; window->field = callback; return previous; }
CALLBACK_SETTER(glfwSetWindowPosCallback, GLFWwindowposfun, posCallback)
CALLBACK_SETTER(glfwSetWindowSizeCallback, GLFWwindowsizefun, sizeCallback)
CALLBACK_SETTER(glfwSetWindowCloseCallback, GLFWwindowclosefun, closeCallback)
CALLBACK_SETTER(glfwSetWindowRefreshCallback, GLFWwindowrefreshfun, refreshCallback)
CALLBACK_SETTER(glfwSetWindowFocusCallback, GLFWwindowfocusfun, focusCallback)
CALLBACK_SETTER(glfwSetWindowIconifyCallback, GLFWwindowiconifyfun, iconifyCallback)
CALLBACK_SETTER(glfwSetWindowMaximizeCallback, GLFWwindowmaximizefun, maximizeCallback)
CALLBACK_SETTER(glfwSetFramebufferSizeCallback, GLFWframebuffersizefun, framebufferSizeCallback)
CALLBACK_SETTER(glfwSetWindowContentScaleCallback, GLFWwindowcontentscalefun, contentScaleCallback)
CALLBACK_SETTER(glfwSetKeyCallback, GLFWkeyfun, keyCallback)
CALLBACK_SETTER(glfwSetCharCallback, GLFWcharfun, charCallback)
CALLBACK_SETTER(glfwSetCharModsCallback, GLFWcharmodsfun, charModsCallback)
CALLBACK_SETTER(glfwSetMouseButtonCallback, GLFWmousebuttonfun, mouseButtonCallback)
CALLBACK_SETTER(glfwSetCursorPosCallback, GLFWcursorposfun, cursorPosCallback)
CALLBACK_SETTER(glfwSetCursorEnterCallback, GLFWcursorenterfun, cursorEnterCallback)
CALLBACK_SETTER(glfwSetScrollCallback, GLFWscrollfun, scrollCallback)
CALLBACK_SETTER(glfwSetScrollDetailCallback, GLFWscrolldetailfun, scrollDetailCallback)
CALLBACK_SETTER(glfwSetTrackpadZoomCallback, GLFWtrackpadzoomfun, trackpadZoomCallback)
CALLBACK_SETTER(glfwSetTrackpadRotateCallback, GLFWtrackpadrotatefun, trackpadRotateCallback)
CALLBACK_SETTER(glfwSetDropCallback, GLFWdropfun, dropCallback)
#undef CALLBACK_SETTER

// ---- Events -----------------------------------------------------------------------------------------------------------

static void MoveCursor(GLFWwindow* window, double x, double y)
{
    // With the cursor disabled the position is virtual and unbounded: it moves by the pointer's deltas (mouse look).
    if (window->cursorMode == GLFW_CURSOR_DISABLED)
    {
        window->cursorX += x - window->touchX;
        window->cursorY += y - window->touchY;
    }
    else
    {
        window->cursorX = x;
        window->cursorY = y;
    }
    window->touchX = x;
    window->touchY = y;
    if (window->cursorPosCallback != NULL)
        window->cursorPosCallback(window, window->cursorX, window->cursorY);
}

static void SetMouseButton(GLFWwindow* window, int button, int action, int mods)
{
    if (button < 0 || button > GLFW_MOUSE_BUTTON_LAST)
        return;
    window->mouseButtons[button] = (char)(action == GLFW_PRESS);
    if (window->mouseButtonCallback != NULL)
        window->mouseButtonCallback(window, button, action, mods);
}

static void Dispatch(GLFWwindow* window, const Event* e)
{
    switch (e->type)
    {
        case EVENT_KEY:
            if (e->a >= 0 && e->a <= GLFW_KEY_LAST)
                window->keys[e->a] = (char)(e->d != GLFW_RELEASE ? GLFW_PRESS : GLFW_RELEASE);
            if (window->keyCallback != NULL)
                window->keyCallback(window, e->a, e->b, e->c, e->d);
            break;
        case EVENT_CHAR:
            if (window->charCallback != NULL)
                window->charCallback(window, (unsigned int)e->a);
            if (window->charModsCallback != NULL)
                window->charModsCallback(window, (unsigned int)e->a, e->b);
            break;
        case EVENT_TOUCH:
            // The first finger down emulates the mouse (cursor and left button); every finger is also readable through
            // bf_android_get_touches for touch controls.
            if (!touchMouse)
            {
                if (window->primaryTouch >= 0)
                {
                    SetMouseButton(window, GLFW_MOUSE_BUTTON_LEFT, GLFW_RELEASE, 0);
                    window->primaryTouch = -1;
                }
                break;
            }
            if (e->b == 0 && window->primaryTouch < 0)
            {
                window->primaryTouch = e->a;
                window->touchX = e->x;
                window->touchY = e->y;
                if (window->cursorMode != GLFW_CURSOR_DISABLED)
                    MoveCursor(window, e->x, e->y);
                if (window->cursorEnterCallback != NULL)
                    window->cursorEnterCallback(window, GLFW_TRUE);
                SetMouseButton(window, GLFW_MOUSE_BUTTON_LEFT, GLFW_PRESS, 0);
            }
            else if (e->a == window->primaryTouch && e->b == 1)
                MoveCursor(window, e->x, e->y);
            else if (e->a == window->primaryTouch && e->b >= 2)
            {
                MoveCursor(window, e->x, e->y);
                SetMouseButton(window, GLFW_MOUSE_BUTTON_LEFT, GLFW_RELEASE, 0);
                window->primaryTouch = -1;
                if (window->cursorEnterCallback != NULL)
                    window->cursorEnterCallback(window, GLFW_FALSE);
            }
            break;
        case EVENT_MOUSE_BUTTON:
            SetMouseButton(window, e->a, e->b, e->c);
            break;
        case EVENT_MOUSE_MOVE:
            MoveCursor(window, e->x, e->y);
            break;
        case EVENT_SCROLL:
            if (window->scrollCallback != NULL)
                window->scrollCallback(window, e->x, e->y);
            if (window->scrollDetailCallback != NULL)
                window->scrollDetailCallback(window, e->x, e->y, 0);
            break;
    }
}

static void PollLocked(GLFWwindow* window)
{
    ApplyWindowLocked(window);
    if (focusPending >= 0)
    {
        int focused = focusPending;
        focusPending = -1;
        if (focused != window->focused)
        {
            window->focused = focused;
            pthread_mutex_unlock(&lock);
            if (window->focusCallback != NULL)
                window->focusCallback(window, focused);
            pthread_mutex_lock(&lock);
        }
    }
    if (closeRequested && !window->shouldClose)
    {
        window->shouldClose = 1;
        pthread_mutex_unlock(&lock);
        if (window->closeCallback != NULL)
            window->closeCallback(window);
        pthread_mutex_lock(&lock);
    }
    for (int i = 0; i < JOYSTICK_CAPACITY; i++)
    {
        if (!gamepadsChanged[i])
            continue;
        gamepadsChanged[i] = 0;
        int present = gamepads[i].present;
        pthread_mutex_unlock(&lock);
        if (joystickCallback != NULL)
            joystickCallback(i, present ? GLFW_CONNECTED : GLFW_DISCONNECTED);
        pthread_mutex_lock(&lock);
    }
    while (eventCount > 0)
    {
        Event e = events[eventHead];
        eventHead = (eventHead + 1) % EVENT_CAPACITY;
        eventCount--;
        // Callbacks run without the lock so they can call back into GLFW.
        pthread_mutex_unlock(&lock);
        Dispatch(window, &e);
        pthread_mutex_lock(&lock);
    }
}

EXPORT void glfwPollEvents(void)
{
    if (mainWindow == NULL)
        return;
    pthread_mutex_lock(&lock);
    PollLocked(mainWindow);
    pthread_mutex_unlock(&lock);
}
EXPORT void glfwWaitEvents(void) { glfwPollEvents(); }
EXPORT void glfwWaitEventsTimeout(double timeout) { (void)timeout; glfwPollEvents(); }
EXPORT void glfwPostEmptyEvent(void) { }

// ---- Input ------------------------------------------------------------------------------------------------------------

EXPORT int glfwGetInputMode(GLFWwindow* window, int mode)
{
    switch (mode)
    {
        case GLFW_CURSOR: return window->cursorMode;
        case GLFW_RAW_MOUSE_MOTION: return GLFW_FALSE;
        default: return GLFW_FALSE;
    }
}
EXPORT void glfwSetInputMode(GLFWwindow* window, int mode, int value)
{
    if (mode == GLFW_CURSOR)
        window->cursorMode = value;
}
EXPORT int glfwRawMouseMotionSupported(void) { return GLFW_FALSE; }
EXPORT const char* glfwGetKeyName(int key, int scancode) { (void)key; (void)scancode; return NULL; }
EXPORT int glfwGetKeyScancode(int key) { return key; }
EXPORT int glfwGetKey(GLFWwindow* window, int key) { return key >= 0 && key <= GLFW_KEY_LAST ? window->keys[key] : GLFW_RELEASE; }
EXPORT int glfwGetMouseButton(GLFWwindow* window, int button) { return button >= 0 && button <= GLFW_MOUSE_BUTTON_LAST ? window->mouseButtons[button] : GLFW_RELEASE; }
EXPORT void glfwGetCursorPos(GLFWwindow* window, double* x, double* y) { if (x) *x = window->cursorX; if (y) *y = window->cursorY; }
EXPORT void glfwSetCursorPos(GLFWwindow* window, double x, double y) { window->cursorX = x; window->cursorY = y; }
static struct GLFWcursor cursors[8];
EXPORT GLFWcursor* glfwCreateCursor(const GLFWimage* image, int x, int y) { (void)image; (void)x; (void)y; return &cursors[0]; }
EXPORT GLFWcursor* glfwCreateStandardCursor(int shape) { (void)shape; return &cursors[0]; }
EXPORT void glfwDestroyCursor(GLFWcursor* cursor) { (void)cursor; }
EXPORT void glfwSetCursor(GLFWwindow* window, GLFWcursor* cursor) { (void)window; (void)cursor; }

EXPORT int glfwJoystickPresent(int jid)
{
    if (jid < 0 || jid >= JOYSTICK_CAPACITY)
        return GLFW_FALSE;
    pthread_mutex_lock(&lock);
    int present = gamepads[jid].present;
    pthread_mutex_unlock(&lock);
    return present;
}
static float axesCopy[JOYSTICK_CAPACITY][6];
static unsigned char buttonsCopy[JOYSTICK_CAPACITY][15];
EXPORT const float* glfwGetJoystickAxes(int jid, int* count)
{
    if (!glfwJoystickPresent(jid)) { if (count) *count = 0; return NULL; }
    pthread_mutex_lock(&lock);
    memcpy(axesCopy[jid], gamepads[jid].axes, sizeof axesCopy[jid]);
    pthread_mutex_unlock(&lock);
    if (count) *count = 6;
    return axesCopy[jid];
}
EXPORT const unsigned char* glfwGetJoystickButtons(int jid, int* count)
{
    if (!glfwJoystickPresent(jid)) { if (count) *count = 0; return NULL; }
    pthread_mutex_lock(&lock);
    memcpy(buttonsCopy[jid], gamepads[jid].buttons, sizeof buttonsCopy[jid]);
    pthread_mutex_unlock(&lock);
    if (count) *count = 15;
    return buttonsCopy[jid];
}
EXPORT const unsigned char* glfwGetJoystickHats(int jid, int* count) { (void)jid; if (count) *count = 0; return NULL; }
static char nameCopy[JOYSTICK_CAPACITY][128];
EXPORT const char* glfwGetJoystickName(int jid)
{
    if (!glfwJoystickPresent(jid))
        return NULL;
    pthread_mutex_lock(&lock);
    memcpy(nameCopy[jid], gamepads[jid].name, sizeof nameCopy[jid]);
    pthread_mutex_unlock(&lock);
    return nameCopy[jid];
}
EXPORT const char* glfwGetJoystickGUID(int jid) { (void)jid; return NULL; }
static void* joystickUser[JOYSTICK_CAPACITY];
EXPORT void glfwSetJoystickUserPointer(int jid, void* p) { if (jid >= 0 && jid < JOYSTICK_CAPACITY) joystickUser[jid] = p; }
EXPORT void* glfwGetJoystickUserPointer(int jid) { return jid >= 0 && jid < JOYSTICK_CAPACITY ? joystickUser[jid] : NULL; }
EXPORT int glfwJoystickIsGamepad(int jid) { return glfwJoystickPresent(jid); } // the activity reports gamepads in the standard layout
EXPORT GLFWjoystickfun glfwSetJoystickCallback(GLFWjoystickfun callback) { GLFWjoystickfun previous = joystickCallback; joystickCallback = callback; return previous; }
EXPORT int glfwUpdateGamepadMappings(const char* text) { (void)text; return GLFW_TRUE; }
EXPORT const char* glfwGetGamepadName(int jid) { return glfwGetJoystickName(jid); }
EXPORT int glfwGetGamepadState(int jid, GLFWgamepadstate* state)
{
    if (!glfwJoystickPresent(jid))
        return GLFW_FALSE;
    pthread_mutex_lock(&lock);
    memcpy(state->buttons, gamepads[jid].buttons, sizeof state->buttons);
    memcpy(state->axes, gamepads[jid].axes, sizeof state->axes);
    pthread_mutex_unlock(&lock);
    return GLFW_TRUE;
}

EXPORT void glfwSetClipboardString(GLFWwindow* window, const char* text) { (void)window; free(clipboard); clipboard = strdup(text != NULL ? text : ""); }
EXPORT const char* glfwGetClipboardString(GLFWwindow* window) { (void)window; return clipboard; }

EXPORT double glfwGetTime(void) { return Now() - timeBase; }
EXPORT void glfwSetTime(double time) { timeBase = Now() - time; }
EXPORT uint64_t glfwGetTimerValue(void) { struct timespec ts; clock_gettime(CLOCK_MONOTONIC, &ts); return (uint64_t)ts.tv_sec * 1000000000u + (uint64_t)ts.tv_nsec; }
EXPORT uint64_t glfwGetTimerFrequency(void) { return 1000000000u; }

// ---- Context ----------------------------------------------------------------------------------------------------------

EXPORT void glfwMakeContextCurrent(GLFWwindow* window)
{
    if (window == NULL)
        eglMakeCurrent(display, EGL_NO_SURFACE, EGL_NO_SURFACE, EGL_NO_CONTEXT);
    else
    {
        EGLSurface surface = window->surface != EGL_NO_SURFACE ? window->surface : placeholderSurface;
        eglMakeCurrent(display, surface, surface, context);
    }
}
EXPORT GLFWwindow* glfwGetCurrentContext(void) { return eglGetCurrentContext() == context && context != EGL_NO_CONTEXT ? mainWindow : NULL; }

/// Presents the frame. While the activity has no surface (paused), waits here until it returns or the app closes, so
/// the game neither renders into nothing nor runs its simulation in the background.
EXPORT void glfwSwapBuffers(GLFWwindow* window)
{
    if (window->noApi)
    {
        // Vulkan presents by itself; this only applies surface changes and waits while there is none (paused).
        pthread_mutex_lock(&lock);
        ApplyWindowLocked(window);
        while (!window->hasSurface && !closeRequested)
        {
            pthread_cond_wait(&windowChanged, &lock);
            ApplyWindowLocked(window);
        }
        pthread_mutex_unlock(&lock);
        return;
    }
    if (window->surface != EGL_NO_SURFACE && !eglSwapBuffers(display, window->surface))
    {
        // EGL_BAD_SURFACE / EGL_CONTEXT_LOST: the surface went away underneath us; the next poll recreates it.
        pthread_mutex_lock(&lock);
        appliedGeneration = -1;
        pthread_mutex_unlock(&lock);
    }
    pthread_mutex_lock(&lock);
    ApplyWindowLocked(window);
    while (window->surface == EGL_NO_SURFACE && !closeRequested)
    {
        pthread_cond_wait(&windowChanged, &lock);
        ApplyWindowLocked(window);
    }
    pthread_mutex_unlock(&lock);
}
EXPORT void glfwSwapInterval(int interval)
{
    swapInterval = interval;
    if (display != EGL_NO_DISPLAY)
        eglSwapInterval(display, interval);
}
EXPORT int glfwExtensionSupported(const char* extension)
{
    const char* list = (const char*)glGetString(GL_EXTENSIONS);
    if (list != NULL && extension != NULL)
    {
        size_t length = strlen(extension);
        for (const char* p = strstr(list, extension); p != NULL; p = strstr(p + 1, extension))
            if ((p == list || p[-1] == ' ') && (p[length] == ' ' || p[length] == '\0'))
                return GLFW_TRUE;
    }
    // Indexed list (core 3.0+).
    GLint count = 0;
    glGetIntegerv(GL_NUM_EXTENSIONS, &count);
    for (GLint i = 0; i < count; i++)
    {
        const char* name = (const char*)glGetStringi(GL_EXTENSIONS, (GLuint)i);
        if (name != NULL && extension != NULL && strcmp(name, extension) == 0)
            return GLFW_TRUE;
    }
    return GLFW_FALSE;
}
/// Core OpenGL ES functions come from libGLESv3 itself; extensions from eglGetProcAddress.
EXPORT GLFWglproc glfwGetProcAddress(const char* name)
{
    void* symbol = glesLibrary != NULL ? dlsym(glesLibrary, name) : NULL;
    if (symbol == NULL)
        symbol = (void*)eglGetProcAddress(name);
    return (GLFWglproc)symbol;
}

// ---- Vulkan: windows made with GLFW_NO_API draw with the device's Vulkan driver (libvulkan.so) ------------------------
typedef void* (*InstanceProcAddress)(void* instance, const char* name);
typedef int (*CreateAndroidSurface)(void* instance, const void* info, const void* allocator, uint64_t* surface);
static void* vulkanLibrary;
static InstanceProcAddress vulkanProcAddress;
static int LoadVulkan(void)
{
    if (vulkanProcAddress != NULL)
        return 1;
    vulkanLibrary = dlopen("libvulkan.so", RTLD_NOW | RTLD_LOCAL);
    if (vulkanLibrary != NULL)
        vulkanProcAddress = (InstanceProcAddress)dlsym(vulkanLibrary, "vkGetInstanceProcAddr");
    return vulkanProcAddress != NULL;
}
EXPORT int glfwVulkanSupported(void) { return LoadVulkan() ? GLFW_TRUE : GLFW_FALSE; }
static const char* requiredExtensions[2] = { "VK_KHR_surface", "VK_KHR_android_surface" };
EXPORT const char** glfwGetRequiredInstanceExtensions(uint32_t* count)
{
    if (!LoadVulkan()) { if (count) *count = 0; return NULL; }
    if (count) *count = 2;
    return requiredExtensions;
}
EXPORT void* glfwGetInstanceProcAddress(void* instance, const char* name) { return LoadVulkan() ? vulkanProcAddress(instance, name) : NULL; }
EXPORT int glfwGetPhysicalDevicePresentationSupport(void* instance, void* device, uint32_t family) { (void)instance; (void)device; (void)family; return GLFW_TRUE; }
/// A VkSurfaceKHR for the activity's current surface (VK_ERROR_SURFACE_LOST_KHR without one).
EXPORT int glfwCreateWindowSurface(void* instance, GLFWwindow* window, const void* allocator, uint64_t* surface)
{
    (void)window;
    if (!LoadVulkan())
        return -7; // VK_ERROR_EXTENSION_NOT_PRESENT
    CreateAndroidSurface create = (CreateAndroidSurface)vulkanProcAddress(instance, "vkCreateAndroidSurfaceKHR");
    if (create == NULL)
        return -7;
    pthread_mutex_lock(&lock);
    ANativeWindow* target = nativeWindow;
    if (target != NULL)
        ANativeWindow_acquire(target);
    pthread_mutex_unlock(&lock);
    if (target == NULL)
        return -1000000000; // VK_ERROR_SURFACE_LOST_KHR
    // VkAndroidSurfaceCreateInfoKHR: sType 1000008000, pNext, flags, window.
    struct { int sType; const void* next; uint32_t flags; ANativeWindow* window; } info = { 1000008000, NULL, 0, target };
    int result = create(instance, &info, allocator, surface);
    ANativeWindow_release(target);
    return result;
}
EXPORT void glfwInitVulkanLoader(void* loader) { (void)loader; }
/// Bumps whenever the activity's surface is replaced or resized: a Vulkan surface made before is then stale.
EXPORT int bf_android_surface_generation(void)
{
    pthread_mutex_lock(&lock);
    int generation = nativeWindowGeneration;
    pthread_mutex_unlock(&lock);
    return generation;
}

// ---- Native handles: none on Android -------------------------------------------------------------------------------------
EXPORT void* glfwGetWin32Window(GLFWwindow* window) { (void)window; return NULL; }
EXPORT void* glfwGetCocoaWindow(GLFWwindow* window) { (void)window; return NULL; }
/// The activity's ANativeWindow, for platform code that needs it.
EXPORT ANativeWindow* glfwGetAndroidWindow(GLFWwindow* window) { (void)window; return nativeWindow; }
