/*
 * CI test of MetricLensStart.exe (.github/workflows/build.yml): built as "MetricLens.exe" into a folder next to a copy of
 * the starter, it writes the command line and every environment variable it got into probe-out.txt in its folder.
 */
#include <windows.h>
#include <stdio.h>

int wmain(void)
{
    wchar_t path[MAX_PATH], *slash, *block, *p;
    FILE *f;
    DWORD len = GetModuleFileNameW(NULL, path, MAX_PATH);
    if (len == 0 || len >= MAX_PATH - 20) return 2;
    slash = wcsrchr(path, L'\\');
    if (!slash) return 2;
    wcscpy_s(slash + 1, MAX_PATH - (slash + 1 - path), L"probe-out.txt");
    if (_wfopen_s(&f, path, L"w, ccs=UTF-8") != 0 || !f) return 3;
    fwprintf(f, L"CMDLINE %ls\n", GetCommandLineW());
    block = GetEnvironmentStringsW();
    for (p = block; p && *p; p += wcslen(p) + 1) fwprintf(f, L"%ls\n", p);
    if (block) FreeEnvironmentStringsW(block);
    fclose(f);
    return 0;
}
