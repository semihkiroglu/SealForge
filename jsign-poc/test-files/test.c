// Minimal unsigned DLL for signing test
// Compile: x86_64-w64-mingw32-gcc -Os -s -shared -o test.dll test.c -Wl,--out-implib,libtest.a

#include <windows.h>

BOOL WINAPI DllMain(HINSTANCE hinstDLL, DWORD fdwReason, LPVOID lpvReserved) {
    return TRUE;
}

__declspec(dllexport) void dummy_function(void) {
    // Does nothing
}
