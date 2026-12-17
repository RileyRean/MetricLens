/*
 * MetricLensStart.exe: what "Start with Windows" runs at sign-in (see src/MetricLens/StartupTask.cs).
 *
 * The Task Scheduler task starts this with the user's highest rights and no UAC prompt. Its environment comes from the
 * user's own HKCU\Environment, which any of the user's programs can change. .NET reads some variables there before any
 * MetricLens code runs (CORECLR_ENABLE_PROFILING + CORECLR_PROFILER_PATH load a DLL into the process; EventPipe and dump
 * settings write files to chosen paths). So this small program, which is not .NET, removes every DOTNET_, COMPlus_,
 * CORECLR_ and COREHOST_ variable and METRICLENS_DATA, then starts MetricLens.exe from its own folder with --autostart.
 *
 * Plain C against kernel32, with the C runtime linked in (/MT): no DLL is loaded from the folder or the PATH, nothing
 * is read from the command line, and it ends as soon as MetricLens.exe is started. Build: see .github/workflows/build.yml.
 */
#define WIN32_LEAN_AND_MEAN
#ifndef UNICODE
#define UNICODE
#endif
#ifndef _UNICODE
#define _UNICODE
#endif
#include <windows.h>

static const wchar_t *const Prefixes[] = { L"DOTNET_", L"COMPLUS_", L"CORECLR_", L"COREHOST_" };
static const wchar_t Exact[] = L"METRICLENS_DATA";

/* Case-insensitive ASCII prefix test (variable names are case-insensitive on Windows). */
static int StartsWith(const wchar_t *s, const wchar_t *prefix)
{
    for (; *prefix; s++, prefix++)
    {
        wchar_t a = *s, b = *prefix;
        if (a >= L'a' && a <= L'z') a = (wchar_t)(a - 32);
        if (a != b) return 0;
    }
    return 1;
}

/* Removes the variables. The block is copied first (it must not change while it is read); in the copy each name is ended
   where its '=' was, so names of any length are handled. Entries for drives ("=C:=C:\\") start with '=' and are kept. */
static int Clean(void)
{
    wchar_t *block = GetEnvironmentStringsW(), *end, *copy, *p;
    SIZE_T chars;
    int ok = 1;
    if (!block) return 0;
    for (end = block; *end; end += lstrlenW(end) + 1) { }
    chars = (SIZE_T)(end - block) + 1;
    copy = (wchar_t *)HeapAlloc(GetProcessHeap(), 0, chars * sizeof(wchar_t));
    if (!copy) { FreeEnvironmentStringsW(block); return 0; }
    CopyMemory(copy, block, chars * sizeof(wchar_t));
    FreeEnvironmentStringsW(block);
    for (p = copy; *p; )
    {
        int len = lstrlenW(p), k, hit = 0;
        wchar_t *eq = p + 1;
        while (*eq && *eq != L'=') eq++;
        if (p[0] != L'=' && *eq == L'=')
        {
            *eq = 0;
            for (k = 0; k < (int)(sizeof(Prefixes) / sizeof(Prefixes[0])); k++) hit |= StartsWith(p, Prefixes[k]);
            if (hit || lstrcmpiW(p, Exact) == 0) ok &= SetEnvironmentVariableW(p, NULL) ? 1 : 0;
        }
        p += len + 1;
    }
    HeapFree(GetProcessHeap(), 0, copy);
    return ok;
}

int WINAPI wWinMain(HINSTANCE instance, HINSTANCE previous, PWSTR args, int show)
{
    wchar_t dir[MAX_PATH], exe[MAX_PATH + 32], cmd[MAX_PATH + 64];
    DWORD len;
    wchar_t *slash;
    STARTUPINFOW si;
    PROCESS_INFORMATION pi;
    (void)instance; (void)previous; (void)args; (void)show;

    /* No DLL is ever looked for in the current folder, and none in this one but the system's. */
    SetDllDirectoryW(L"");

    len = GetModuleFileNameW(NULL, dir, MAX_PATH);
    if (len == 0 || len >= MAX_PATH) return 2;
    slash = dir + len;
    while (slash > dir && *slash != L'\\') slash--;
    if (slash == dir) return 2;
    *slash = 0;

    if (!Clean()) return 3;

    lstrcpyW(exe, dir);
    lstrcatW(exe, L"\\MetricLens.exe");
    lstrcpyW(cmd, L"\"");
    lstrcatW(cmd, exe);
    lstrcatW(cmd, L"\" --autostart");

    ZeroMemory(&si, sizeof(si));
    si.cb = sizeof(si);
    ZeroMemory(&pi, sizeof(pi));
    if (!CreateProcessW(exe, cmd, NULL, NULL, FALSE, 0, NULL, dir, &si, &pi)) return 4;
    CloseHandle(pi.hThread);
    CloseHandle(pi.hProcess);
    return 0;
}
