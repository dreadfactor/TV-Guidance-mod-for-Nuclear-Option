#include <d3dcompiler.h>
#include <cstdio>
#include <initializer_list>
int main(){
    for(auto entry : {"Meter","Grade"}){
        ID3DBlob *code=nullptr,*errors=nullptr;
        HRESULT hr=D3DCompileFromFile(L"Thermal.hlsl",nullptr,nullptr,entry,"cs_5_0",D3DCOMPILE_OPTIMIZATION_LEVEL3,0,&code,&errors);
        if(errors) fprintf(stderr,"%s",(char*)errors->GetBufferPointer());
        if(FAILED(hr)) return 1;
        printf("static const unsigned char %s[]={",entry);
        for(size_t i=0;i<code->GetBufferSize();i++) printf("%u,",((unsigned char*)code->GetBufferPointer())[i]);
        puts("};");
        code->Release();
    }
}
