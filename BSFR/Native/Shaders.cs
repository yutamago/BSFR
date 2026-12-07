namespace BSFR.Native
{
    // HLSL for the density mask, compiled at runtime with Windows' d3dcompiler_47.dll.
    internal static class Shaders
    {
        internal const string Source = @"
cbuffer Foveation : register(b0)
{
    float4 centers[2];    // xy: gaze point of each eye, in pixels
    float4 inverseRadii;  // xy: 1 / inner ellipse radii, zw: 1 / outer ellipse radii, in pixels
    float4 settings;      // x: depth written into skipped pixels, y: 1 to keep one block in four outside the outer ellipse, z: 1 to show skipped pixels in magenta
    float4 safe;          // squared ellipse distances beyond which pixels 3 px away are in the same region: x: outside the inner, y: inside the outer, z: outside the outer
    float4 keep[2];       // per eye, a rectangle that's always drawn (left, top, right, bottom, in pixels): BSFR's panel
};

Texture2DArray<float4> source : register(t0);

struct Vertex
{
    float4 position : SV_Position;
    uint eye : SV_RenderTargetArrayIndex;
};

// Pixels are skipped in 2x2 blocks, the GPU's shading quads. Region 0, inside the inner ellipse: none. Region 1:
// every other block, as a checkerboard. Region 2, outside the outer ellipse if enabled: three blocks in four.
// Squared distances to the gaze point, as a fraction of the inner (x) and outer (y) ellipse.
float2 EllipseDistances(int2 pixel, uint eye)
{
    float2 d = float2(pixel) + 0.5 - centers[eye].xy;
    float2 inner = d * inverseRadii.xy;
    float2 outer = d * inverseRadii.zw;
    return float2(dot(inner, inner), dot(outer, outer));
}

bool InKeep(int2 pixel, uint eye)
{
    float2 p = float2(pixel) + 0.5;
    float4 r = keep[eye];
    return p.x >= r.x && p.y >= r.y && p.x < r.z && p.y < r.w;
}

uint RegionAt(int2 pixel, uint eye, float2 distances)
{
    return distances.x < 1 || InKeep(pixel, eye) ? 0 : settings.y != 0 && distances.y >= 1 ? 2 : 1;
}

uint Region(int2 pixel, uint eye)
{
    return RegionAt(pixel, eye, EllipseDistances(pixel, eye));
}

bool IsSkippedIn(uint region, uint2 block)
{
    return region == 1 ? ((block.x ^ block.y) & 1) != 0 : region == 2 && ((block.x | block.y) & 1) != 0;
}

bool IsSkipped(int2 pixel, uint eye)
{
    return IsSkippedIn(Region(pixel, eye), uint2(pixel) >> 1);
}

// A triangle covering the whole target, once per eye.
Vertex FullscreenVS(uint id : SV_VertexID, uint instance : SV_InstanceID)
{
    Vertex v;
    float2 uv = float2((id << 1) & 2, id & 2);
    v.position = float4(uv * float2(2, -2) + float2(-1, 1), settings.x, 1);
    v.eye = instance;
    return v;
}

// Writes the near-plane depth into skipped pixels, so every scene draw fails the depth test there.
void MaskPS(Vertex v)
{
    if (!IsSkipped(int2(v.position.xy), v.eye))
    {
        discard;
    }
}

// Adds a drawn pixel to the average, nearer pixels weighing more. Near a region's edge, the neighbor picked may not
// be drawn, so it's checked there.
void Gather(int2 nearest, int2 pixel, uint eye, uint2 size, bool check, inout float4 sum, inout float weight)
{
    if (any(nearest < 0) || nearest.x >= (int)size.x || nearest.y >= (int)size.y || (check && IsSkipped(nearest, eye)))
    {
        return;
    }

    float2 offset = float2(nearest - pixel);
    float w = 1.0 / dot(offset, offset);
    sum += source.Load(int4(nearest, eye, 0)) * w;
    weight += w;
}

// Fills skipped pixels from the nearest pixels of the drawn blocks around them. With a depth target bound, the depth
// test already limits it to skipped pixels.
[earlydepthstencil]
float4 FillPS(Vertex v) : SV_Target
{
    int2 pixel = int2(v.position.xy);
    float2 distances = EllipseDistances(pixel, v.eye);
    uint region = RegionAt(pixel, v.eye, distances);
    int2 block = pixel >> 1;
    if (!IsSkippedIn(region, uint2(block)))
    {
        discard;
    }

    bool check = region == 1 ? distances.x <= safe.x || (settings.y != 0 && distances.y >= safe.y) : distances.y <= safe.z;

    if (settings.z != 0)
    {
        return float4(1, 0, 1, 1);
    }

    uint2 size;
    uint layers;
    source.GetDimensions(size.x, size.y, layers);
    int2 before = block * 2 - 1;
    int2 after = block * 2 + 2;
    float4 sum = 0;
    float weight = 0;

    // In the checkerboard, the blocks left, right, above and below are drawn. With three in four skipped, only blocks
    // with even coordinates are: they're left and right of a block in an even row, above and below one in an even
    // column, and at the corners of the others.
    if (region == 1 || (block.y & 1) == 0)
    {
        Gather(int2(before.x, pixel.y), pixel, v.eye, size, check, sum, weight);
        Gather(int2(after.x, pixel.y), pixel, v.eye, size, check, sum, weight);
    }

    if (region == 1 || (block.x & 1) == 0)
    {
        Gather(int2(pixel.x, before.y), pixel, v.eye, size, check, sum, weight);
        Gather(int2(pixel.x, after.y), pixel, v.eye, size, check, sum, weight);
    }

    if (weight == 0)
    {
        Gather(before, pixel, v.eye, size, check, sum, weight);
        Gather(int2(after.x, before.y), pixel, v.eye, size, check, sum, weight);
        Gather(int2(before.x, after.y), pixel, v.eye, size, check, sum, weight);
        Gather(after, pixel, v.eye, size, check, sum, weight);
    }

    return weight > 0 ? sum / weight : float4(0, 0, 0, 1);
}

// Shows the regions over the image: a tint for each, their edges, and the gaze point.
float4 OverlayPS(Vertex v) : SV_Target
{
    int2 pixel = int2(v.position.xy);
    if (InKeep(pixel, v.eye))
    {
        discard;
    }

    float gaze = length(float2(pixel) + 0.5 - centers[v.eye].xy);
    if (gaze < 6)
    {
        return float4(1, 1, 1, 0.9);
    }

    if (gaze < 9)
    {
        return float4(0, 0, 0, 0.9);
    }

    // Distance to each edge, roughly in pixels.
    float2 distances = EllipseDistances(pixel, v.eye);
    float innerEdge = abs(sqrt(distances.x) - 1) / max(inverseRadii.x, inverseRadii.y);
    float outerEdge = abs(sqrt(distances.y) - 1) / max(inverseRadii.z, inverseRadii.w);
    if (innerEdge < 2)
    {
        return float4(0.2, 1, 0.3, 0.9);
    }

    if (settings.y != 0 && outerEdge < 2)
    {
        return float4(1, 0.3, 0.2, 0.9);
    }

    uint region = RegionAt(pixel, v.eye, distances);
    if (region == 0)
    {
        discard;
    }

    return region == 1 ? float4(1, 0.85, 0.1, 0.18) : float4(1, 0.2, 0.1, 0.3);
}
";
    }
}
