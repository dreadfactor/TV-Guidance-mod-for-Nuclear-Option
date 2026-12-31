Texture2D<float4> Scene : register(t0);
Texture2D<float> Classes : register(t1);
Texture2D<float4> Particles : register(t2);
RWTexture2D<float> Adapted : register(u0);
RWTexture2D<float4> Output : register(u1);
cbuffer Parameters : register(b0) { float dt, whiteHot, linearSpace, pad; }
groupshared float2 energy[256];

float luma(float3 c) { return dot(c, float3(.2126,.7152,.0722)); }

[numthreads(16,16,1)]
void Meter(uint3 id : SV_GroupThreadID, uint i : SV_GroupIndex)
{
    uint w,h;
    Scene.GetDimensions(w,h);
    float2 sum = 0;
    for (uint j=0; j<16; ++j)
    {
        uint2 xy = id.xy + 16 * uint2(j%4,j/4);
        float y = luma(Scene.Load(int3((xy*2+1)*uint2(w,h)/128,0)).rgb);
        float m = Classes.Load(int3((xy*2+1)*uint2(w,h)/128,0));
        float energySample = min(y,.85);
        sum += float2(energySample + 1.8*energySample*energySample + .55*smoothstep(.64,1,m),energySample);
    }
    energy[i] = sum;
    GroupMemoryBarrierWithGroupSync();
    for (uint stride=128; stride>0; stride>>=1)
    {
        if (i<stride) energy[i] += energy[i+stride];
        GroupMemoryBarrierWithGroupSync();
    }
    if (!i)
    {
        float old = Adapted[uint2(0,0)];
        float2 moments = energy[0]/4096;
        float spread = sqrt(max(0,(moments.x-moments.y)/1.8-moments.y*moments.y));
        float target = moments.x + .35*spread;
        Adapted[uint2(0,0)] = lerp(old,target,1-exp(-dt*(target>old ? 5 : 1.65)));
    }
}

groupshared float surface[32][24];
groupshared float tile[32][24];

float signal(int2 p, float level, out float kind)
{
    float3 c = Scene[p].rgb;
    float y = luma(c);
    float m = Classes[p];
    float gain = .18;
    float tone = y/(gain+y);
    float green = smoothstep(.015,.16,(c.g-max(c.r,c.b))/(.07+y));
    float blue = smoothstep(.025,.25,(c.b-c.r)/(.08+y));
    float neutral = min(c.r,min(c.g,c.b));
    float snow = smoothstep(.6,1.35,neutral) * (1-smoothstep(.06,.32,(max(c.r,max(c.g,c.b))-neutral)/(.1+y)));
    float land = .248 + .178*tone - .045*green - .145*blue;
    float relief = y/(2.2+y);
    land = lerp(land,.048 + .209*relief,snow);
    kind = m < .12 && y < .0001 ? -1 : (m > .38 && m < .7 ? 1 : 0);
    float v = kind < 0 ? .235 : land;
    if (m>.12) v = .24 + .13*tone;
    if (m>.38 && m<.7) v = .237 + .15*tone;
    if (m>.7) v = .575 - .142*y/(.24+y);
    if (m>.81) v = .67 - .073*tone;
    if (m>.94) v = .832 - .064*tone;
    float3 radiance = Particles[p].rgb;
    float3 fx = saturate(radiance);
    float density = saturate(1-fx.b + .5*(fx.r+fx.g));
    if (density > .002) kind = 0;
    float fire = smoothstep(.015,.38,max(fx.r-fx.b,1.8*(fx.r-fx.g))) * smoothstep(.03,.45,fx.r);
    float cover = smoothstep(.001,.12,density);
    if (m<.12) v = lerp(v,max(v,.32+.085*tone),cover);
    float smokeLight = luma(radiance.rgg);
    float smoke = .37 + .15*density + .215*smokeLight/(.75+smokeLight);
    float hot = lerp(smoke, .81 + .13*y/(1+y), fire);
    float flash = smoothstep(.08,.65,max(max(radiance.r,radiance.g),radiance.b-1));
    float flare = max(smoothstep(1.6,4.0,y) * smoothstep(.002,.08,density),smoothstep(5,12,y));
    flash = max(flash,flare);
    if (flash > .002) kind = 0;
    hot = max(hot,.87*flash);
    float plume = smoothstep(.02,.4,fx.r) * smoothstep(.015,.16,fx.r-fx.g);
    float exhaust = max(0,radiance.b-1) * smoothstep(.03,.25,(radiance.r-radiance.g)/(.04+radiance.r));
    float jet = .55*radiance.r+.45*exhaust;
    float intensity = jet/(.29+jet);
    float particle = lerp(v,max(v,hot),max(flash,max(smoothstep(0,.55,density),plume)));
    v = lerp(particle,lerp(particle,max(particle,.91),intensity),smoothstep(.001,.036,exhaust));
    return saturate(v + (1-2*whiteHot)*.145*(level/(.5+level)-.375));
}

[numthreads(16,16,1)]
void Grade(uint3 tid : SV_DispatchThreadID, uint3 lane : SV_GroupThreadID, uint i : SV_GroupIndex)
{
    uint w,h;
    Scene.GetDimensions(w,h);
    int2 p = tid.xy;
    int2 origin = p-int2(lane.xy)-int2(4,8);
    float level = Adapted[uint2(0,0)];
    for (uint j=i; j<768; j+=256)
    {
        int2 t = int2(j%24,j/24);
        tile[t.y][t.x] = signal(clamp(origin+t,0,int2(w,h)-1),level,surface[t.y][t.x]);
    }
    GroupMemoryBarrierWithGroupSync();
    if (tid.x>=w || tid.y>=h) return;
    int x = lane.x+4, z = lane.y+8;
    float center = tile[z][x];
    float nearMean = .25*(tile[z][x-1]+tile[z][x+1]+tile[z-1][x]+tile[z+1][x]);
    float farMean = .125*(tile[z][x-4]+tile[z][x+4]+tile[z-4][x]+tile[z+4][x]+
        tile[z-3][x-3]+tile[z-3][x+3]+tile[z+3][x-3]+tile[z+3][x+3]);
    float diagonal = .25*(tile[z-1][x-1]+tile[z-1][x+1]+tile[z+1][x-1]+tile[z+1][x+1]);
    float midMean = .125*(tile[z][x-2]+tile[z][x+2]+tile[z-2][x]+tile[z+2][x]+
        tile[z-2][x-2]+tile[z-2][x+2]+tile[z+2][x-2]+tile[z+2][x+2]);
    float optical = center*.19 + nearMean*.36 + diagonal*.23 + midMean*.16 + farMean*.06;
    optical = lerp(optical,center,.28);
    float delta = optical-farMean;
    float contrast = 1.13 - .17*level/(.5+level);
    float v = .45 + contrast*(optical-.45) + .029*delta/(.06+abs(delta));
    float material = Classes[p];
    float3 fx = Particles[p].rgb;
    float coverage = saturate(1-min(1,fx.b)+.5*(fx.r+fx.g));
    if (material>.7 && material<.81) v += .021*delta/(.029+abs(delta)) * (1-smoothstep(.04,.11,abs(delta)));
    if (material<.12 && coverage<.002)
    {
        float detail = center - farMean;
        v += .032*detail/(.009+abs(detail)) * (1-smoothstep(.04,.12,abs(detail)));
    }
    if (material>.38 && material<.7)
    {
        float detail = center - farMean;
        v += .024*detail/(.008+abs(detail)) * (1-smoothstep(.04,.09,abs(detail)));
    }
    v = lerp(v,.45+contrast*(optical-.45),.8*smoothstep(.02,.4,coverage));
    float kind = surface[z][x];
    if (kind != 0)
    {
        bool up = true, down = true;
        [loop]
        for (int k = 1; k <= 8 && (up || down); ++k)
        {
            float above = up ? surface[z-k][x] : 0;
            float below = down ? surface[z+k][x] : 0;
            if (above == -kind || below == -kind)
            {
                int stepY = above == -kind ? -1 : 1;
                int edge = z + stepY*k;
                float midpoint = .5*(tile[edge][x]+tile[edge-stepY][x]);
                float t = smoothstep(0,7,k-1);
                float tone = lerp(midpoint,center,t);
                v = lerp(.45+contrast*(tone-.45),v,t*t);
                break;
            }
            up = above == kind;
            down = below == kind;
        }
    }
    v = saturate(lerp(1-v,v,whiteHot));
    if (linearSpace) v = pow(v,2.2);
    Output[p] = float4(v,v,v,1);
}
