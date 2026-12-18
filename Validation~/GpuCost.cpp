#define NOMINMAX
#include <d3d11.h>
#include <d3dcompiler.h>
#include <wrl/client.h>
#include <algorithm>
#include <string>
#include <cmath>
#include <cstdio>
#include <fstream>
#include <iostream>
#include <stdexcept>
#include <vector>

using Microsoft::WRL::ComPtr;

void check(HRESULT hr)
{
    if (FAILED(hr)) throw std::runtime_error("D3D error " + std::to_string(hr));
}

ComPtr<ID3DBlob> compile(const std::string& source, const char* entry, const char* target)
{
    ComPtr<ID3DBlob> code, error;
    auto hr = D3DCompile(source.data(), source.size(), nullptr, nullptr, nullptr, entry, target,
        D3DCOMPILE_OPTIMIZATION_LEVEL3, 0, &code, &error);
    if (error) std::cerr << static_cast<char*>(error->GetBufferPointer());
    check(hr);
    return code;
}

struct Fixture
{
    UINT width, height, joints, rows, stride;
    std::vector<float> layout, expected;
    std::vector<char> packets;

    explicit Fixture(const char* path)
    {
        std::ifstream file(path, std::ios::binary);
        file.exceptions(std::ios::badbit | std::ios::failbit);
        auto read = [&](void* data, size_t n) { file.read(static_cast<char*>(data), n); };
        for (auto p : {&width, &height, &joints, &rows, &stride}) read(p, 4);
        if (width > 256 || height > 4096 || joints > 256 || rows != 256 || stride > 1024 || stride % 4)
            throw std::runtime_error("Invalid fixture");
        layout.resize(width * height * 4);
        read(layout.data(), layout.size() * 4);
        stride += 4;
        expected.resize(rows * joints * 4);
        packets.resize(rows * stride);
        for (UINT y = 0; y < rows; y++)
        {
            read(packets.data() + y * stride, stride);
            read(expected.data() + y * joints * 4, joints * 16);
        }
    }
};

void measure(IDXGIAdapter1* adapter, const Fixture& f, ID3DBlob* vs, ID3DBlob* ps)
{
    DXGI_ADAPTER_DESC1 desc{};
    check(adapter->GetDesc1(&desc));
    if (desc.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) return;
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> context;
    check(D3D11CreateDevice(adapter, D3D_DRIVER_TYPE_UNKNOWN, nullptr, 0, nullptr, 0,
        D3D11_SDK_VERSION, &device, nullptr, &context));
    ComPtr<ID3D11VertexShader> vertex;
    ComPtr<ID3D11PixelShader> pixel;
    check(device->CreateVertexShader(vs->GetBufferPointer(), vs->GetBufferSize(), nullptr, &vertex));
    check(device->CreatePixelShader(ps->GetBufferPointer(), ps->GetBufferSize(), nullptr, &pixel));
    context->VSSetShader(vertex.Get(), nullptr, 0);
    context->PSSetShader(pixel.Get(), nullptr, 0);
    context->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    auto bind = [&](UINT slot, UINT width, UINT height, DXGI_FORMAT format, const void* data, UINT pitch)
    {
        D3D11_TEXTURE2D_DESC spec{width, height, 1, 1, format, {1, 0}, D3D11_USAGE_IMMUTABLE, D3D11_BIND_SHADER_RESOURCE};
        D3D11_SUBRESOURCE_DATA src{data, pitch, 0};
        ComPtr<ID3D11Texture2D> tex;
        ComPtr<ID3D11ShaderResourceView> view;
        check(device->CreateTexture2D(&spec, &src, &tex));
        check(device->CreateShaderResourceView(tex.Get(), nullptr, &view));
        context->PSSetShaderResources(slot, 1, view.GetAddressOf());
    };
    const auto format = DXGI_FORMAT_R32G32B32A32_FLOAT;
    bind(0, f.width, f.height, format, f.layout.data(), f.width * 16);
    bind(1, f.stride / 4, f.rows, DXGI_FORMAT_R8G8B8A8_UNORM, f.packets.data(), f.stride);
    D3D11_TEXTURE2D_DESC out{f.joints, f.rows, 1, 1, format, {1, 0}, D3D11_USAGE_DEFAULT, D3D11_BIND_RENDER_TARGET};
    ComPtr<ID3D11Texture2D> target, staging;
    ComPtr<ID3D11RenderTargetView> view;
    check(device->CreateTexture2D(&out, nullptr, &target));
    check(device->CreateRenderTargetView(target.Get(), nullptr, &view));
    context->OMSetRenderTargets(1, view.GetAddressOf(), nullptr);
    out.Usage = D3D11_USAGE_STAGING;
    out.BindFlags = 0;
    out.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    check(device->CreateTexture2D(&out, nullptr, &staging));
    D3D11_VIEWPORT viewport{0, 0, float(f.joints), float(f.rows), 0, 1};
    context->RSSetViewports(1, &viewport);
    context->Draw(3, 0);
    context->CopyResource(staging.Get(), target.Get());
    D3D11_MAPPED_SUBRESOURCE mapped{};
    check(context->Map(staging.Get(), 0, D3D11_MAP_READ, 0, &mapped));
    float worst = 0;
    for (UINT y = 0; y < f.rows; y++)
    {
        auto row = reinterpret_cast<float*>(static_cast<char*>(mapped.pData) + y * mapped.RowPitch);
        for (UINT i = 0; i < f.joints * 4; i++)
        {
            float error = std::abs(row[i] - f.expected[y * f.joints * 4 + i]);
            if (!(error < 1e-5f)) throw std::runtime_error("GPU mismatch row=" + std::to_string(y) + " value=" + std::to_string(row[i]));
            worst = std::max(worst, error);
        }
    }
    context->Unmap(staging.Get(), 0);
    std::printf("GPU %ls maxDelta=%.3g", desc.Description, worst);
    auto query = [&](D3D11_QUERY type)
    {
        D3D11_QUERY_DESC spec{type, 0};
        ComPtr<ID3D11Query> q;
        check(device->CreateQuery(&spec, &q));
        return q;
    };
    auto timer = query(D3D11_QUERY_TIMESTAMP_DISJOINT);
    auto start = query(D3D11_QUERY_TIMESTAMP);
    auto end = query(D3D11_QUERY_TIMESTAMP);
    auto wait = [&](ID3D11Query* q, auto& value)
    {
        HRESULT hr;
        while ((hr = context->GetData(q, &value, sizeof(value), 0)) == S_FALSE) SwitchToThread();
        check(hr);
    };
    for (UINT rows : {256, 64, 16, 1})
    {
        viewport.Height = float(rows);
        context->RSSetViewports(1, &viewport);
        const int loops = rows > 64 ? 8 : 32;
        std::vector<double> samples;
        for (int i = -8; i < 41; i++)
        {
            context->Begin(timer.Get());
            context->End(start.Get());
            for (int j = 0; j < loops; j++) context->Draw(3, 0);
            context->End(end.Get());
            context->End(timer.Get());
            UINT64 a, b;
            D3D11_QUERY_DATA_TIMESTAMP_DISJOINT result;
            wait(timer.Get(), result);
            wait(start.Get(), a);
            wait(end.Get(), b);
            if (!result.Disjoint && b > a && i >= 0) samples.push_back(1e6 * (b - a) / result.Frequency / loops);
        }
        if (samples.size() < 30) throw std::runtime_error("Insufficient valid timestamps");
        std::sort(samples.begin(), samples.end());
        std::printf(" %u=%.2f/%.2fus", rows, samples[samples.size()/2], samples[samples.size()*95/100]);
    }
    std::puts("");
}

int main(int argc, char** argv)
try
{
    if (argc < 3) throw std::runtime_error("GpuCost.exe TNMCData.cginc model.gpu [...]");
    std::ifstream file(argv[1]);
    if (!file) throw std::runtime_error("Missing include");
    std::string source((std::istreambuf_iterator<char>(file)), {});
    source += R"(
float4 vertex(uint id : SV_VertexID) : SV_Position
{
    return float4(id == 2 ? 3 : -1, id == 1 ? 3 : -1, 0, 1);
}
float4 pixel(float4 pos : SV_Position) : SV_Target
{
    TNMCView v;
    TNMCFieldView f;
    float4 q;
    uint2 origin = uint2(0, pos.y);
    if (!TNMCTryOpen(origin + uint2(1, 0), TNMCTextureWord(origin, 0), v)) return 0;
    if (!TNMCTryField(v, 2, f)) return 0;
    if (!TNMCTryRead(f, (uint)pos.x, q)) return 0;
    return q;
}
)";
    auto vs = compile(source, "vertex", "vs_5_0");
    auto ps = compile(source, "pixel", "ps_5_0");
    ComPtr<IDXGIFactory1> factory;
    check(CreateDXGIFactory1(IID_PPV_ARGS(&factory)));
    for (int k = 2; k < argc; k++)
    {
        Fixture fixture(argv[k]);
        std::puts(argv[k]);
        std::vector<UINT> devices;
        for (UINT i = 0; ; i++)
        {
            ComPtr<IDXGIAdapter1> adapter;
            auto status = factory->EnumAdapters1(i, &adapter);
            if (status == DXGI_ERROR_NOT_FOUND) break;
            check(status);
            DXGI_ADAPTER_DESC1 desc{};
            check(adapter->GetDesc1(&desc));
            if (desc.Flags & DXGI_ADAPTER_FLAG_SOFTWARE || std::find(devices.begin(), devices.end(), desc.DeviceId) != devices.end())
                continue;
            devices.push_back(desc.DeviceId);
            measure(adapter.Get(), fixture, vs.Get(), ps.Get());
        }
        if (devices.empty()) throw std::runtime_error("No hardware adapters found");
    }
}
catch (const std::exception& error)
{
    std::cerr << error.what() << std::endl;
    return 1;
}
