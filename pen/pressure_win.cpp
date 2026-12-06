// Read only the vendor pen-pressure collection, never the keyboard or mouse.
#define NOMINMAX
#include <windows.h>
#include <setupapi.h>
extern "C" {
#include <hidsdi.h>
}
#include <cstdio>
#include <vector>
#include <string_view>
#include "ShengPen.hpp"

int main(int argc,char **argv) {
    bool listen = argc == 2 && std::string_view(argv[1]) == "--listen";
    if (argc != 1 && !listen) { std::puts("usage: pen-pressure [--listen]"); return 2; }
    GUID hid{}; HidD_GetHidGuid(&hid);
    auto devices=SetupDiGetClassDevsW(&hid,nullptr,nullptr,DIGCF_DEVICEINTERFACE|DIGCF_PRESENT);
    if (devices==INVALID_HANDLE_VALUE) return 1;
    bool found=false; int rc=0;
    for(DWORD i=0;;++i) {
        SP_DEVICE_INTERFACE_DATA item{}; item.cbSize=sizeof(item);
        if(!SetupDiEnumDeviceInterfaces(devices,nullptr,&hid,i,&item)) {if(GetLastError()!=ERROR_NO_MORE_ITEMS) rc=1; break;}
        DWORD size=0; SetupDiGetDeviceInterfaceDetailW(devices,&item,nullptr,0,&size,nullptr);
        if(size<sizeof(SP_DEVICE_INTERFACE_DETAIL_DATA_W)) continue;
        std::vector<BYTE> storage(size);
        auto path=reinterpret_cast<SP_DEVICE_INTERFACE_DETAIL_DATA_W*>(storage.data()); path->cbSize=sizeof(*path);
        if(!SetupDiGetDeviceInterfaceDetailW(devices,&item,path,size,nullptr,nullptr)) continue;
        auto open=[&](DWORD access){return CreateFileW(path->DevicePath,access,FILE_SHARE_READ|FILE_SHARE_WRITE,nullptr,OPEN_EXISTING,0,nullptr);};
        HANDLE h=open(0); if(h==INVALID_HANDLE_VALUE) continue;
        HIDD_ATTRIBUTES id{}; id.Size=sizeof(id); HIDP_CAPS caps{}; PHIDP_PREPARSED_DATA pp=nullptr;
        bool eligible=HidD_GetAttributes(h,&id) && id.VendorID==0x22 && (id.ProductID==0x4d80 || id.ProductID==0x5081) && HidD_GetPreparsedData(h,&pp);
        if(eligible) {
            eligible=HidP_GetCaps(pp,&caps)==HIDP_STATUS_SUCCESS && caps.InputReportByteLength>=3;
            // Check for input value Report ID 5 rather than assuming all top-level
            // collections of the same physical HID expose the pressure channel.
            USHORT n=caps.NumberInputValueCaps; std::vector<HIDP_VALUE_CAPS> values(n);
            eligible=eligible && n && HidP_GetValueCaps(HidP_Input,values.data(),&n,pp)==HIDP_STATUS_SUCCESS &&
                std::any_of(values.begin(),values.begin()+n,[](const auto &v){return v.ReportID==5 && v.BitSize==16;});
            HidD_FreePreparsedData(pp);
        }
        CloseHandle(h); if(!eligible) continue;
        found=true; std::printf("pressure collection: %04x:%04x, report bytes=%u\n",id.VendorID,id.ProductID,caps.InputReportByteLength);
        if(!listen) continue;
        h=open(GENERIC_READ); if(h==INVALID_HANDLE_VALUE){std::fprintf(stderr,"open failed: %lu\n",GetLastError());rc=1;break;}
        std::vector<uint8_t> buffer(caps.InputReportByteLength); DWORD bytes=0;
        while(ReadFile(h,buffer.data(),static_cast<DWORD>(buffer.size()),&bytes,nullptr)) {
            auto p=sheng::pressure(id.ProductID==0x4d80?nvt::StylusModel::M80p:nvt::StylusModel::P81c,std::span(buffer).first(bytes));
            if(p){std::printf("%u\n",*p);std::fflush(stdout);}
        }
        std::fprintf(stderr,"pressure stream closed: %lu\n",GetLastError()); CloseHandle(h);rc=1;break;
    }
    SetupDiDestroyDeviceInfoList(devices);
    if(!found) std::puts("No matching Focus Pen pressure collection is present.");
    return rc?rc:(found?0:3);
}
