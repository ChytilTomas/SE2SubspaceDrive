// Subspace Drive: warp field vertex shader. The engine safe-zone vertex shader, except for the slots handed to the pixel shader
// (warpfieldpixel.hlsl), which ray-marches the field as a volume and needs the ellipsoid itself, not the surface point:
//   NormalView        the field centre in view space (captured by the camera-space transform, which leaves the position alone)
//   TexCoordClose     the travel axis (model +Z) in view space, xy ...
//   TangentView       ... raw model uv (u around the axis, v bow -> stern), axis z
//   TexCoordFar       (|z| sin th, cos th w): their ratio is the model's aspect (major / minor semi-axis), exact at every vertex
//                     whatever the model's size (th, the polar angle, comes from the model's v = 1 - th / pi; w = the distance
//                     from the axis), and both vanish where the ratio is undefined (poles, equator), so they interpolate cleanly.
// The engine's scrolling texture coordinates are rebuilt from the raw uv in the pixel shader (threat mode).
#define USE_CUSTOM_OBJECT_SPACE_TRANSFORM
#define USE_CUSTOM_CAMERA_SPACE_TRANSFORM
// Template_features.hlsli must be the first included file in hlsl.
#include <Geometry/Template_Features.hlsli>

#include <Geometry/Materials/SafeZoneInputs.hlsli>

#include <Common/Frame.hlsli>
#include <Geometry/Template_Vertex.hlsli>

static float3 FieldOrigin = float3(0, 0, 0);

float4 CustomObjectSpaceTransform(
    const VertexRaw vertexInput,
    const uint vertexID,
    const in ColorScaleCustomData entityInstanceCustomData,
    const in SafeZoneFieldMaterial materialInstance,
    const in EmptyCustomData instanceCustomData,
    const in EmptyCustomData globalCustomData,
    const float4 positionObjectSpace,
    bool previousFrame)
{
    return float4(positionObjectSpace.xyz * entityInstanceCustomData.Scale, positionObjectSpace.w);
}

float4 CustomCameraSpaceTransform(
    const in matrix cameraTransform,
    const VertexRaw vertexInput,
    in uint vertexID,
    const in ColorScaleCustomData entityInstanceCustomData,
    const in SafeZoneFieldMaterial materialInstance,
    const in EmptyCustomData instanceCustomData,
    const in EmptyCustomData globalCustomData,
    const float4 positionCameraSpace)
{
    float3 origin = cameraTransform[3].xyz;
    if (Camera_.CameraCompositeRenderView())
        origin = mul(float4(origin, 1), Camera_.ViewAt0Matrix).xyz;
    FieldOrigin = origin;
    return positionCameraSpace;
}

void __MaterialVertex(
    const in VertexRaw vertexRaw,
    const in VertexMaterialInput materialInput,
    const in SafeZoneFieldMaterial materialInstance,
    const in ColorScaleCustomData entityInstanceCustomData,
    const in EmptyCustomData instanceCustomData,
    const in EmptyCustomData globalCustomData,
    inout SafeZoneStageTransfer output)
{
    float3 axis = normalize(mul(float3(0, 0, 1), materialInput.ObjectToViewSpace3x3));
    output.TexCoordClose = axis.xy;
    // Model (make-bubble-mod.py): p = M (sin th cos ph / aspect, sin th sin ph / aspect, cos th), v = 1 - th / pi.
    float3 p = materialInput.PositionObjectSpace.xyz;
    float th = 3.14159265 * materialInput.TexCoord0.y;          // th or pi - th: the same sin and |cos|
    output.TexCoordFar = float2(abs(p.z) * sin(th), abs(cos(th)) * length(p.xy));
    output.NormalView = FieldOrigin;
    output.TangentView = float4(materialInput.TexCoord0, axis.z, 0);
}

#include <Geometry/Passes/Pass_Vertex.hlsli>
