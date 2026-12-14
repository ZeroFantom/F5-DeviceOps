// Synthetic x64 SDKs for a disposable Windows CI runner. No hardware access.
#include <windows.h>
#include <oleauto.h>
#include <cwchar>
#define SDK extern "C" __declspec(dllexport)

static SAFEARRAY* strings(const wchar_t* a, const wchar_t* b) {
    SAFEARRAY* array = SafeArrayCreateVector(VT_BSTR, 0, 2);
    if (!array) return nullptr;
    const wchar_t* values[] = {a, b};
    for (LONG i = 0; i < 2; ++i) {
        BSTR value = SysAllocString(values[i]);
        HRESULT result = value ? SafeArrayPutElement(array, &i, value) : E_OUTOFMEMORY;
        SysFreeString(value);
        if (FAILED(result)) { SafeArrayDestroy(array); return nullptr; }
    }
    return array;
}

static bool initialized;
static bool written[2];
static int writes[2];
SDK int FixtureZoneWrites(int index) { return index >= 0 && index < 2 ? writes[index] : -1; }
SDK int MLAPI_Initialize() {
    initialized = true;
    written[0] = true; written[1] = false;
    writes[0] = writes[1] = 0;
    return 0;
}
SDK int MLAPI_Release() { initialized = false; return 0; }
SDK int MLAPI_GetDeviceInfo(SAFEARRAY** types, SAFEARRAY** counts) {
    if (!initialized) return -1;
    *types = strings(L"MB", L"Keyboard");
    *counts = strings(L"2", L"1");
    return (*types && *counts) ? 0 : -1;
}
SDK int MLAPI_SetLedColor(BSTR type, DWORD index, DWORD r, DWORD g, DWORD b) {
    if (!initialized || wcscmp(type, L"MB") || index >= 2 || r != 255 || g != 128 || b != 0) return -1;
    ++writes[index];
    written[index] = true;
    return 0;
}
SDK int MLAPI_GetLedColor(BSTR type, DWORD index, DWORD* r, DWORD* g, DWORD* b) {
    if (!initialized || wcscmp(type, L"MB") || index >= 2) return -1;
    if (!written[index]) { *r = *g = *b = 0; return 0; }
    *r = 255; *g = 128; *b = 0;
    return 0;
}
static bool targeted;
SDK bool LogiLedInit() { initialized = true; return true; }
SDK bool LogiLedSetTargetDevice(int mask) { targeted = initialized && mask == 7; return targeted; }
SDK bool LogiLedSetLightingForTargetZone(int device, int zone, int r, int g, int b) {
    return targeted && device == 3 && zone >= 0 && zone < 2 && r == 100 && g == 50 && b == 0;
}
SDK void LogiLedShutdown() { initialized = false; targeted = false; }
