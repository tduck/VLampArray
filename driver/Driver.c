/*++
    VLampArray - virtual HID LampArray minidriver (UMDF 2).

    Stage 0: minimal driver skeleton used to prove the toolchain builds and
    links a UMDF2 DLL. The HID/LampArray logic is added in later stages.
--*/

// windows.h and WDF (via ntstatus.h) both define STATUS_* codes; let ntstatus.h win.
#define WIN32_NO_STATUS
#include <windows.h>
#undef WIN32_NO_STATUS
#include <ntstatus.h>
#include <wdf.h>

DRIVER_INITIALIZE           DriverEntry;
EVT_WDF_DRIVER_DEVICE_ADD   VLampEvtDeviceAdd;

NTSTATUS
DriverEntry(
    _In_ PDRIVER_OBJECT  DriverObject,
    _In_ PUNICODE_STRING RegistryPath
    )
{
    WDF_DRIVER_CONFIG config;

    WDF_DRIVER_CONFIG_INIT(&config, VLampEvtDeviceAdd);

    return WdfDriverCreate(DriverObject,
                           RegistryPath,
                           WDF_NO_OBJECT_ATTRIBUTES,
                           &config,
                           WDF_NO_HANDLE);
}

NTSTATUS
VLampEvtDeviceAdd(
    _In_    WDFDRIVER       Driver,
    _Inout_ PWDFDEVICE_INIT DeviceInit
    )
{
    WDFDEVICE device;

    UNREFERENCED_PARAMETER(Driver);

    // A HID minidriver sits below mshidumdf as a filter-style function driver.
    WdfFdoInitSetFilter(DeviceInit);

    return WdfDeviceCreate(&DeviceInit, WDF_NO_OBJECT_ATTRIBUTES, &device);
}
