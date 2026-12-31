#include <d3d11.h>
#include <wrl/client.h>
#include "obj/kernels.h"

using Microsoft::WRL::ComPtr;
struct Pipeline {
    ComPtr<ID3D11DeviceContext> context;
    ComPtr<ID3D11CommandList> commands;
    ComPtr<ID3D11Buffer> params;
};

#define CHECK(call) if(FAILED(call)) return __LINE__
extern "C" __declspec(dllexport) int CreateThermalPipeline(ID3D11Texture2D* scene, ID3D11Texture2D* mask, ID3D11Texture2D* effects, Pipeline** result){
    Pipeline state;
    ComPtr<ID3D11Device> device;
    scene->GetDevice(&device);
    device->GetImmediateContext(&state.context);
    ComPtr<ID3D11DeviceContext> cmd;
    CHECK(device->CreateDeferredContext(0,&cmd));
    D3D11_TEXTURE2D_DESC desc;
    scene->GetDesc(&desc);
    const UINT w=desc.Width,h=desc.Height;
    D3D11_SHADER_RESOURCE_VIEW_DESC view{};
    view.ViewDimension=D3D11_SRV_DIMENSION_TEXTURE2D;
    view.Texture2D.MipLevels=1;
    view.Format=DXGI_FORMAT_R16G16B16A16_FLOAT;
    ComPtr<ID3D11ShaderResourceView> color,classes,heat;
    CHECK(device->CreateShaderResourceView(scene,&view,&color));
    view.Format=DXGI_FORMAT_R8_UNORM;
    CHECK(device->CreateShaderResourceView(mask,&view,&classes));
    view.Format=DXGI_FORMAT_R16G16B16A16_FLOAT;
    CHECK(device->CreateShaderResourceView(effects,&view,&heat));
    ComPtr<ID3D11Texture2D> output,history;
    desc.Format=DXGI_FORMAT_R16G16B16A16_FLOAT;
    desc.BindFlags=D3D11_BIND_UNORDERED_ACCESS;
    desc.MiscFlags=0;
    CHECK(device->CreateTexture2D(&desc,nullptr,&output));
    desc.Width=desc.Height=1;
    desc.Format=DXGI_FORMAT_R32_FLOAT;
    float initial=.3f;
    D3D11_SUBRESOURCE_DATA init{&initial,4,0};
    CHECK(device->CreateTexture2D(&desc,&init,&history));
    ComPtr<ID3D11UnorderedAccessView> dst,meter;
    CHECK(device->CreateUnorderedAccessView(output.Get(),nullptr,&dst));
    CHECK(device->CreateUnorderedAccessView(history.Get(),nullptr,&meter));
    D3D11_BUFFER_DESC cb{16,D3D11_USAGE_DEFAULT,D3D11_BIND_CONSTANT_BUFFER,0,0,0};
    CHECK(device->CreateBuffer(&cb,nullptr,&state.params));
    ComPtr<ID3D11ComputeShader> measure,grade;
    CHECK(device->CreateComputeShader(Meter,sizeof Meter,nullptr,&measure));
    CHECK(device->CreateComputeShader(Grade,sizeof Grade,nullptr,&grade));
    ID3D11ShaderResourceView* inputs[]={color.Get(),classes.Get(),heat.Get()};
    ID3D11UnorderedAccessView* outputs[]={meter.Get(),dst.Get()};
    cmd->CSSetConstantBuffers(0,1,state.params.GetAddressOf());
    cmd->CSSetShaderResources(0,3,inputs);
    cmd->CSSetUnorderedAccessViews(0,2,outputs,nullptr);
    cmd->CSSetShader(measure.Get(),nullptr,0);
    cmd->Dispatch(1,1,1);
    cmd->CSSetShader(grade.Get(),nullptr,0);
    cmd->Dispatch((w+15)/16,(h+15)/16,1);
    cmd->ClearState();
    cmd->CopyResource(scene,output.Get());
    CHECK(cmd->FinishCommandList(FALSE,&state.commands));
    *result=new Pipeline(state);
    return 0;
}

static void __stdcall Render(int flags,void* data){
    if(flags<0){ delete static_cast<Pipeline*>(data); return; }
    auto state=static_cast<Pipeline*>(data);
    float p[]={float(flags>>2)/1000000.f,float(flags&1),float((flags>>1)&1),0};
    state->context->UpdateSubresource(state->params.Get(),0,nullptr,p,0,0);
    state->context->ExecuteCommandList(state->commands.Get(),TRUE);
}
extern "C" __declspec(dllexport) auto Callback(){ return &Render; }
