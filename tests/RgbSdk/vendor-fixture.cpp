// Synthetic x64 SDKs for a disposable Windows CI runner. No hardware access.
#include <windows.h>
#include <oleauto.h>
#include <cwchar>
#define SDK extern "C" __declspec(dllexport)

static SAFEARRAY* strings(const wchar_t* a, const wchar_t* b, const wchar_t* c = nullptr) {
    const LONG count = c ? 3 : 2;
    SAFEARRAY* array = SafeArrayCreateVector(VT_BSTR, 0, count);
    if (!array) return nullptr;
    const wchar_t* values[] = {a, b, c};
    for (LONG i = 0; i < count; ++i) {
        BSTR value = SysAllocString(values[i]);
        HRESULT result = value ? SafeArrayPutElement(array, &i, value) : E_OUTOFMEMORY;
        SysFreeString(value);
        if (FAILED(result)) { SafeArrayDestroy(array); return nullptr; }
    }
    return array;
}

static bool initialized;
struct Color { DWORD r, g, b; };
static Color colors[2];
static bool solid[2];
static bool direct;
// Two LEDs on one area must remain distinct in the direct API.
static const wchar_t* leds[] = {L"0:Mainboard", L"3:JARGB_V2_1", L"3:JARGB_V2_2"};
static int zone(BSTR type, DWORD index) {
    if (!initialized || !type || wcscmp(type, L"MSI_MB")) return -1;
    return index == 0 ? 0 : (index == 3 ? 1 : -1);
}
static int writes[2];
SDK int FixtureZoneWrites(int index) { return index >= 0 && index < 2 ? writes[index] : -1; }
SDK int MLAPI_Initialize() {
    initialized = true;
    direct = false;
    colors[0] = {255, 128, 0}; colors[1] = {17, 34, 51};
    solid[0] = solid[1] = false;
    writes[0] = writes[1] = 0;
    return 0;
}
SDK int MLAPI_Release() { initialized = false; return 0; }
SDK int MLAPI_GetDeviceInfo(SAFEARRAY** types, SAFEARRAY** counts) {
    if (!initialized) return -1;
    *types = strings(L"MSI_MB", L"Keyboard");
    *counts = strings(L"2", L"1");
    return (*types && *counts) ? 0 : -1;
}
SDK int MLAPI_GetLedName(BSTR type, SAFEARRAY** names) {
    if (zone(type, 0) < 0) return -102;
    *names = strings(leds[0], leds[1], leds[2]);
    return *names ? 0 : -1;
}
SDK int MLAPI_GetLedInfo(BSTR type, DWORD index, BSTR* name, SAFEARRAY** styles) {
    if (zone(type, index) < 0) return -102;
    *name = SysAllocString(index == 0 ? L"Mainboard" : L"JARGB_V2_1");
    *styles = strings(L"Rainbow", index==0 ? L"No animation" : L"NoAnimation", index == 0 ? L"Direct All Sync" : nullptr);
    return *name && *styles ? 0 : -1;
}
SDK int MLAPI_SetLedStyle(BSTR type, DWORD index, BSTR style) {
    int pos = zone(type, index);
    if (pos < 0) return -102;
    if (style && !wcscmp(style, L"Direct All Sync") && pos == 0) {
        direct = true;
        return 0;
    }
    if (!style || wcscmp(style, index==0 ? L"No animation" : L"NoAnimation")) return -103;
    solid[pos] = true;
    return 0;
}
SDK int MLAPI_SetLedColor(BSTR type, DWORD index, DWORD r, DWORD g, DWORD b) {
    int pos = zone(type, index);
    if (pos < 0) return -102;
    if (!solid[pos] || direct) return -103;
    // Black hangs inside native code. Green returns a timeout without writing.
    if (r == g && g == b && r <= 1) { Sleep(30000); return -2; }
    if (r == 0 && g == 255 && b == 0) return -2;
    const bool lateAck = r == 255 && g == 0 && b == 255;
    if (!lateAck && (r != 255 || g != 128 || b != 0)) return -103;
    ++writes[pos];
    colors[pos] = {r, g, b};
    return lateAck ? -2 : 0;
}
SDK int MLAPI_SetLedColorsSync(BSTR type, SAFEARRAY** names, DWORD* r, DWORD* g, DWORD* b) {
    if (zone(type, 0) < 0 || !direct || writes[0] || writes[1]) return -103;
    VARTYPE vt = VT_EMPTY;
    if (!names || !*names || SafeArrayGetDim(*names) != 1 ||
        FAILED(SafeArrayGetVartype(*names, &vt)) || vt != VT_BSTR ||
        (*names)->rgsabound[0].lLbound != 0 || (*names)->rgsabound[0].cElements != 3 ||
        !r || !g || !b) return -101;
    for (LONG i = 0; i < 3; ++i) {
        BSTR name = nullptr;
        if (FAILED(SafeArrayGetElement(*names, &i, &name))) return -101;
        bool matches = name && !wcscmp(name, leds[i]);
        SysFreeString(name);
        if (!matches || r[i] != r[0] || g[i] != g[0] || b[i] != b[0]) return -101;
    }
    // Both methods hang on dark gray. Red is rejected, blue misses the second area.
    if (*r == 1 && *g == 1 && *b == 1) { Sleep(30000); return -2; }
    if (*r == 255 && *g == 0 && *b == 0) return -103;
    colors[0] = {*r, *g, *b};
    if (!(*r == 0 && *g == 0 && *b == 255)) colors[1] = colors[0];
    ++writes[0]; ++writes[1];
    return 0;
}
SDK int MLAPI_GetLedColor(BSTR type, DWORD index, DWORD* r, DWORD* g, DWORD* b) {
    int pos = zone(type, index);
    if (pos < 0) return -102;
    *r = colors[pos].r; *g = colors[pos].g; *b = colors[pos].b;
    return 0;
}
static bool targeted;
SDK bool LogiLedInit() { initialized = true; return true; }
SDK bool LogiLedSetTargetDevice(int mask) { targeted = initialized && mask == 7; return targeted; }
SDK bool LogiLedSetLightingForTargetZone(int device, int zone, int r, int g, int b) {
    return targeted && device == 3 && zone >= 0 && zone < 2 && r == 100 && g == 50 && b == 0;
}
SDK void LogiLedShutdown() { initialized = false; targeted = false; }
