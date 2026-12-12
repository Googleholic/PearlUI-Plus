// The glass of PearUI's menus, drawn in one pass from a live picture of what is behind them. See PearGlass.cpp.
//
// Every pixel knows how far it is from the nearest edge (a signed distance to the rounded rectangle). Near the edge the surface curves down
// like a bevel, so the light is bent and shows what is further in; in the middle the glass is flat and nearly clear.
//
// The model (a quarter circle bevel of 24 that bends by 48, hardly any tint or blur, seven readings for the colour split, a key and a fill
// light on the rim) follows two open recreations of Apple's material: Kyant0/AndroidLiquidGlass (Apache 2.0) and 0kzh/glisse (MIT).

struct Card { float2 centre, half_; float radius; float frost; float2 unused; };   // frost: 0 clear .. 1 text behind can't be read

cbuffer Glass : register(b0)
{
    float2 size;        // of the window, px
    float scale;        // px per DIP
    float shadow;       // strength of the shadow
    float2 blurStep;    // one step of the blur, in uv
    float blurSigma;    // in steps
    uint count;
    float night;        // 1: dark mode
    float3 unused;
    Card cards[24];
};

Texture2D Picture : register(t0);   // what is behind, with mips
Texture2D Frost : register(t1);     // the same, strongly blurred
SamplerState Smooth : register(s0);

struct V { float4 pos : SV_Position; float2 uv : TEXCOORD; };

V Full(uint id : SV_VertexID)
{
    V v;
    v.uv = float2((id << 1) & 2, id & 2);
    v.pos = float4(v.uv * float2(2, -2) + float2(-1, 1), 0, 1);
    return v;
}

float4 Blur(V v) : SV_Target
{
    float3 sum = 0;
    float total = 0;
    int reach = min((int)ceil(blurSigma * 2.6), 24);
    [loop] for (int i = -reach; i <= reach; i++)
    {
        float w = exp(-i * i / (2 * blurSigma * blurSigma));
        sum += Picture.SampleLevel(Smooth, v.uv + i * blurStep, blurStep.y == 0 ? 2 : 0).rgb * w;
        total += w;
    }
    return float4(sum / total, 1);
}

float Distance(float2 p, float2 half_, float radius)
{
    float2 q = abs(p) - half_ + radius;
    return length(max(q, 0)) + min(max(q.x, q.y), 0) - radius;
}

// Is the new picture (t1) different from the one shown (t0), where the glass shows it? Only pixels that differ are left to be counted.
void Differs(V v)
{
    float2 px = v.pos.xy;
    bool seen = false;
    [loop] for (uint i = 0; i < count; i++)
        if (all(abs(px - cards[i].centre) < cards[i].half_ + 8 * scale)) seen = true;   // and a little around it, for the blur
    if (!seen) discard;
    float3 d = abs(Picture.Load(int3(px, 0)).rgb - Frost.Load(int3(px, 0)).rgb);
    if (max(d.r, max(d.g, d.b)) < 1.5 / 255) discard;
}

// Nine readings of a smaller copy, weighted as a Gaussian: soft without showing its pixels.
float3 Behind(float2 px, float level)
{
    float2 uv = px / size, o = exp2(level) / size;
    float3 sum = Picture.SampleLevel(Smooth, uv, level).rgb * 4;
    sum += (Picture.SampleLevel(Smooth, uv + float2(o.x, 0), level).rgb + Picture.SampleLevel(Smooth, uv - float2(o.x, 0), level).rgb
          + Picture.SampleLevel(Smooth, uv + float2(0, o.y), level).rgb + Picture.SampleLevel(Smooth, uv - float2(0, o.y), level).rgb) * 2;
    sum += Picture.SampleLevel(Smooth, uv + o, level).rgb + Picture.SampleLevel(Smooth, uv - o, level).rgb
         + Picture.SampleLevel(Smooth, uv + float2(o.x, -o.y), level).rgb + Picture.SampleLevel(Smooth, uv + float2(-o.x, o.y), level).rgb;
    return sum / 16;
}

// Which way is out, turning gradually round the corners.
float2 Outward(float2 p, float2 half_, float radius)
{
    float turn = min(radius * 1.5, min(half_.x, half_.y));
    float2 q = abs(p) - half_ + turn;
    float2 n = q.x > 0 || q.y > 0 ? normalize(max(q, 0) + 1e-5) : (q.x > q.y ? float2(1, 0) : float2(0, 1));
    return n * float2(p.x < 0 ? -1 : 1, p.y < 0 ? -1 : 1);
}

float Grey(float3 c) { return dot(c, float3(0.2126, 0.7152, 0.0722)); }

float4 Draw(V v) : SV_Target
{
    float2 px = v.uv * size;
    float edge = 1e6, dark = 0;
    uint at = 0;
    [loop] for (uint i = 0; i < count; i++)
    {
        float d = Distance(px - cards[i].centre, cards[i].half_, cards[i].radius);
        if (d < edge) { edge = d; at = i; }
        float s = max(Distance(px - cards[i].centre - float2(0, 4 * scale), cards[i].half_, cards[i].radius), 0) / (8 * scale);
        dark = max(dark, shadow * exp(-0.5 * s * s));
    }
    float cover = saturate(0.5 - edge);
    if (cover <= 0) return float4(0, 0, 0, dark);

    float2 p = px - cards[at].centre, half_ = cards[at].half_;
    float thin = min(half_.x, half_.y), frost = cards[at].frost;
    float bevel = min(24 * scale, thin * 0.85);
    float x = saturate(-edge / bevel);                       // 0 at the rim, 1 where the glass is flat
    float2 normal = Outward(p, half_, cards[at].radius);
    float2 way = normalize(normal + 0.5 * p / max(length(p), 1));   // a little towards the middle, as a thick lens does
    float pull = 2 * bevel * (1 - sqrt(saturate((2 - x) * x)));

    // The colours part where the light is bent: red is bent most, blue least.
    float2 from = px - way * pull, spread = -way * pull * 0.14;
    float level = log2(max(scale, 1)) + lerp(0.35, 1.4, frost);
    float wide = max(level, log2(max(length(spread) / 2.5, 1)));
    float3 colour = 0;
    static const float3 weights[7] = { {3, 0, 0}, {2, 1, 0}, {1, 2, 0}, {0, 3, 0}, {0, 2, 1}, {0, 1, 2}, {0, 0, 3} };
    [loop] for (int k = 0; k < 7; k++) colour += Behind(from + spread * (3 - k) / 3.0, wide) * weights[k];
    colour /= float3(6, 9, 6);

    float3 soft = Frost.SampleLevel(Smooth, from / size, 0).rgb;
    colour = lerp(colour, soft, frost * smoothstep(0.1, 0.9, x));

    float grey = Grey(colour);
    colour = saturate(lerp(grey, colour, 1.5));

    // Just enough tint for the text: next to none over a background that suits it, more over one that doesn't.
    float around = Grey(Frost.SampleLevel(Smooth, px / size, 0).rgb);
    float4 tint = night > 0.5
        ? float4(0.07, 0.07, 0.09, lerp(0.16, 0.56, smoothstep(0.12, 0.75, around)) + 0.06 * frost)
        : float4(1, 1, 1, lerp(0.62, 0.30, smoothstep(0.2, 0.8, around)) + 0.06 * frost);
    colour = lerp(colour, tint.rgb, tint.a * lerp(0.55, 1, x));   // the rim stays clearest

    // A key light from the top left and its echo at the bottom right: a fine line on the rim and a soft glow inside it.
    float lineLight = saturate(1.25 + edge / (1.3 * scale)), glow = saturate(1 + edge / (9 * scale));
    float facing = dot(normal, float2(-0.7071, -0.7071));
    float lit = (0.30 + 0.70 * max(saturate(facing), 0.7 * saturate(-facing))) * max(0.95 * lineLight, 0.26 * glow * glow);
    colour += (1 - colour) * lit;

    return float4(saturate(colour) * cover, cover + dark * (1 - cover));
}
