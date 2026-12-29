#pragma once
// Applies small, verified data patches to a game process that was created suspended.
// Mod Studio passes them in EDMW_STUDIO_PATCHES as "RVA:EXPECTED:VALUE;..." with
// hexadecimal four-byte fields in file byte order. Longer lists continue in EDMW_STUDIO_PATCHES_2
// to EDMW_STUDIO_PATCHES_8. The executable on disk is not changed.
#include <windows.h>
#include <winternl.h>
#include <cstdint>
#include <cstring>
#include <string>
#include <vector>

namespace edmw {
struct LaunchPatch {
    uint32_t rva = 0;
    uint8_t expected[4]{};
    uint8_t value[4]{};
};

inline bool ParseHex(const std::wstring& text, size_t offset, size_t digits, uint32_t& result) {
    if (offset + digits > text.size()) return false;
    result = 0;
    for (size_t index = offset; index < offset + digits; ++index) {
        const wchar_t c = text[index];
        uint32_t digit = 0;
        if (c >= L'0' && c <= L'9') digit = static_cast<uint32_t>(c - L'0');
        else if (c >= L'A' && c <= L'F') digit = static_cast<uint32_t>(c - L'A') + 10u;
        else return false;
        result = result * 16u + digit;
    }
    return true;
}

inline bool ParseLaunchPatches(const std::wstring& text, std::vector<LaunchPatch>& patches) {
    constexpr size_t kLength = 26; // RRRRRRRR:EEEEEEEE:VVVVVVVV
    patches.clear();
    for (size_t offset = 0; offset < text.size(); offset += kLength + 1) {
        LaunchPatch patch;
        uint32_t expected = 0, value = 0;
        if (!ParseHex(text, offset, 8, patch.rva) || !ParseHex(text, offset + 9, 8, expected) ||
            !ParseHex(text, offset + 18, 8, value) || text[offset + 8] != L':' || text[offset + 17] != L':' ||
            (offset + kLength < text.size() && text[offset + kLength] != L';'))
            return false;
        for (int index = 0; index < 4; ++index) {
            patch.expected[index] = static_cast<uint8_t>(expected >> (24 - 8 * index));
            patch.value[index] = static_cast<uint8_t>(value >> (24 - 8 * index));
        }
        patches.push_back(patch);
    }
    return true;
}

// Reads and removes the variables, so the game does not inherit them.
inline bool TakeLaunchPatches(std::vector<LaunchPatch>& patches) {
    patches.clear();
    // The longest value that Windows allows for a variable.
    static wchar_t buffer[32768];
    bool valid = true;
    for (int part = 1; part <= 8; ++part) {
        std::wstring name = L"EDMW_STUDIO_PATCHES";
        if (part > 1) name += L"_" + std::to_wstring(part);
        const DWORD length = GetEnvironmentVariableW(name.c_str(), buffer, _countof(buffer));
        if (length == 0) continue;
        SetEnvironmentVariableW(name.c_str(), nullptr);
        std::vector<LaunchPatch> next;
        if (length >= _countof(buffer) || !ParseLaunchPatches(std::wstring(buffer, length), next)) valid = false;
        else patches.insert(patches.end(), next.begin(), next.end());
    }
    return valid;
}

inline bool ApplyLaunchPatches(HANDLE process, const std::vector<LaunchPatch>& patches) {
    if (patches.empty()) return true;
    using QueryProcess = NTSTATUS(NTAPI*)(HANDLE, PROCESSINFOCLASS, PVOID, ULONG, PULONG);
    const HMODULE ntdll = GetModuleHandleW(L"ntdll.dll");
    const auto query = ntdll ? reinterpret_cast<QueryProcess>(
        reinterpret_cast<void*>(GetProcAddress(ntdll, "NtQueryInformationProcess"))) : nullptr;
    PROCESS_BASIC_INFORMATION information{};
    if (!query || query(process, ProcessBasicInformation, &information, sizeof(information), nullptr) < 0) return false;
    uint32_t imageBase = 0;
    SIZE_T transferred = 0;
    // PEB32::ImageBaseAddress; both launchers and the game are x86.
    if (!ReadProcessMemory(process, reinterpret_cast<const uint8_t*>(information.PebBaseAddress) + 8,
            &imageBase, sizeof(imageBase), &transferred) || transferred != sizeof(imageBase) || imageBase == 0)
        return false;
    for (const LaunchPatch& patch : patches) {
        void* target = reinterpret_cast<void*>(static_cast<uintptr_t>(imageBase + patch.rva));
        uint8_t current[4]{};
        if (!ReadProcessMemory(process, target, current, sizeof(current), &transferred) ||
            transferred != sizeof(current) || memcmp(current, patch.expected, sizeof(current)) != 0)
            return false;
        DWORD protection = 0, ignored = 0;
        if (!VirtualProtectEx(process, target, sizeof(current), PAGE_READWRITE, &protection)) return false;
        const bool written = WriteProcessMemory(process, target, patch.value, sizeof(patch.value), &transferred) &&
            transferred == sizeof(patch.value);
        const bool restored = VirtualProtectEx(process, target, sizeof(current), protection, &ignored) != FALSE;
        if (!written || !restored) return false;
    }
    return true;
}
}
