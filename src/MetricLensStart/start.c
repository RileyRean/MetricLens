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

/* The name of an entry "NAME=value" (entries for drives start with '=' and are kept) is copied into name. */
static int NameOf(const wchar_t *entry, wchar_t *name, int size)
{
    int i = 0;
    if (entry[0] == L'=') return 0;
    while (entry[i] && entry[i] != L'=' && i < size - 1) { name[i] = entry[i]; i++; }
    name[i] = 0;
    return entry[i] == L'=';
}

static int Clean(void)
{
    /* Names are collected first and removed after: the block must not change while it is read. */
    static wchar_t names[256][256];
    int count = 0, n;
    wchar_t *block = GetEnvironmentStringsW(), *p;
    if (!block) return 0;
    for (p = block; *p && count < 256; p += lstrlenW(p) + 1)
    {
        wchar_t name[256];
        int k, hit = 0;
        if (!NameOf(p, name, 256)) continue;
        for (k = 0; k < (int)(sizeof(Prefixes) / sizeof(Prefixes[0])); k++) hit |= StartsWith(name, Prefixes[k]);
        if (!hit && lstrcmpiW(name, Exact) != 0) continue;
        lstrcpynW(names[count++], name, 256);
    }
    FreeEnvironmentStringsW(block);
    for (n = 0; n < count; n++)
        if (!SetEnvironmentVariableW(names[n], NULL)) return 0;
    /* More than 256 such names: run again until none is left (or give up rather than start with one). */
    return count < 256 ? 1 : Clean();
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
