#define SDK extern "C" __declspec(dllexport)
static bool initialized;
static bool targeted;
SDK bool LogiLedInit() { initialized = true; return true; }
SDK bool LogiLedSetTargetDevice(int mask) { targeted = initialized && mask == 7; return targeted; }
SDK bool LogiLedSetLightingForTargetZone(int device, int zone, int r, int g, int b) {
    return targeted && device == 3 && zone >= 0 && zone < 2 && r == 100 && g == 50 && b == 0;
}
SDK void LogiLedShutdown() { initialized = false; targeted = false; }
