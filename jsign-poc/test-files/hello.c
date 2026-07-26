// Minimal unsigned Windows executable for signing test
// Compile: x86_64-w64-mingw32-gcc -Os -s -o hello.exe hello.c
#include <windows.h>

int WINAPI WinMain(HINSTANCE hInst, HINSTANCE hPrev, LPSTR lpCmd, int nShow) {
    // Does nothing - just exists for signing test
    return 0;
}
