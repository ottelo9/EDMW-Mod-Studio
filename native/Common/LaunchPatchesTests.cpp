#define WIN32_LEAN_AND_MEAN
#include "LaunchPatches.h"
#include <cstdio>

// The child must observe the patched value in its own read-only data.
extern const volatile uint8_t kTarget[4];
const volatile uint8_t kTarget[4] = { 0xD7, 0xA3, 0x28, 0xC1 };

int wmain(int argc, wchar_t**) {
    if (argc == 2) {
        if (GetEnvironmentVariableW(L"EDMW_STUDIO_PATCHES", nullptr, 0) != 0 ||
            GetEnvironmentVariableW(L"EDMW_STUDIO_PATCHES_2", nullptr, 0) != 0) return 3;
        return kTarget[0] == 0x00 && kTarget[1] == 0x00 && kTarget[2] == 0xF0 && kTarget[3] == 0xC1 ? 42 : 4;
    }
    std::vector<edmw::LaunchPatch> patches;
    if (!edmw::TakeLaunchPatches(patches) || !patches.empty()) { printf("Missing patches must be a no-op.\n"); return 1; }
    for (const wchar_t* invalid : { L"1", L"00000000:00000000:0000000G", L"00000000:00000000:00000000,", L"00000000-00000000:00000000" })
        if (edmw::ParseLaunchPatches(invalid, patches)) { printf("An invalid patch was accepted.\n"); return 1; }

    // A long list is split over several variables. An invalid part makes the whole list invalid, and all parts are removed.
    std::wstring part;
    for (int index = 0; index < 1200; ++index) part += index ? L";00000000:00000000:00000001" : L"00000000:00000000:00000001";
    for (const bool valid : { true, false }) {
        if (!SetEnvironmentVariableW(L"EDMW_STUDIO_PATCHES", part.c_str()) || !SetEnvironmentVariableW(L"EDMW_STUDIO_PATCHES_2", valid ? part.c_str() : L"1") ||
            !SetEnvironmentVariableW(L"EDMW_STUDIO_PATCHES_8", L"00000008:00000000:00000002")) return 1;
        const bool taken = edmw::TakeLaunchPatches(patches);
        if (taken != valid || (valid && (patches.size() != 2401 || patches.back().rva != 8 || patches.back().value[3] != 2)) ||
            GetEnvironmentVariableW(L"EDMW_STUDIO_PATCHES_2", nullptr, 0) != 0 || GetEnvironmentVariableW(L"EDMW_STUDIO_PATCHES_8", nullptr, 0) != 0) {
            printf("A long list of patches was not read correctly.\n"); return 1;
        }
    }

    wchar_t path[MAX_PATH];
    if (!GetModuleFileNameW(nullptr, path, _countof(path))) return 1;
    const auto rva = static_cast<uint32_t>(reinterpret_cast<uintptr_t>(&kTarget[0]) -
        reinterpret_cast<uintptr_t>(GetModuleHandleW(nullptr)));
    for (const bool matching : { true, false }) {
        wchar_t text[64];
        swprintf_s(text, L"%08X:%s:0000F0C1", rva, matching ? L"D7A328C1" : L"00000000");
        if (!SetEnvironmentVariableW(L"EDMW_STUDIO_PATCHES", text) || !edmw::TakeLaunchPatches(patches) || patches.size() != 1) return 1;
        std::wstring command = L"\"" + std::wstring(path) + L"\" child";
        STARTUPINFOW startup{}; startup.cb = sizeof(startup);
        PROCESS_INFORMATION child{};
        if (!CreateProcessW(path, command.data(), nullptr, nullptr, FALSE, CREATE_SUSPENDED, nullptr, nullptr, &startup, &child)) return 1;
        const bool applied = edmw::ApplyLaunchPatches(child.hProcess, patches);
        DWORD exitCode = 0;
        if (applied) { ResumeThread(child.hThread); WaitForSingleObject(child.hProcess, 10000); GetExitCodeProcess(child.hProcess, &exitCode); }
        else TerminateProcess(child.hProcess, 0);
        CloseHandle(child.hThread); CloseHandle(child.hProcess);
        if (applied != matching || (matching && exitCode != 42)) { printf("Launch patch check failed (%lu).\n", exitCode); return 1; }
    }
    printf("LAUNCH PATCHES PASS: suspended-process data patch, mismatch rejection, parsing and environment cleanup.\n");
    return 0;
}
