// Subspace Drive: singularity core vertex shader (2.5 m generator). The engine safe-zone vertex shader; it only hands the core's
// own frame to the pixel shader (corepixel.hlsl), which ray-marches the volume and needs the sphere itself, not the surface point:
//   NormalView                       the core centre in view space
//   TexCoordClose, TangentView.z     the block's model +X axis in view space
//   TexCoordFar, TangentView.w       the block's model +Z axis in view space
#define USE_CUSTOM_CAMERA_SPACE_TRANSFORM
// Template_features.hlsli must be the first included file in hlsl.
#include <Geometry/Template_Features.hlsli>

#include <Geometry/Materials/SafeZoneInputs.hlsli>

#include <Common/Frame.hlsli>
#include <Geometry/Template_Vertex.hlsli>

static float3 CoreOrigin = float3(0, 0, 0);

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
    CoreOrigin = origin;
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
    float3 x = normalize(mul(float3(1, 0, 0), materialInput.ObjectToViewSpace3x3));
    float3 z = normalize(mul(float3(0, 0, 1), materialInput.ObjectToViewSpace3x3));
    output.NormalView = CoreOrigin;
    output.TexCoordClose = x.xy;
    output.TexCoordFar = z.xy;
    output.TangentView = float4(materialInput.TexCoord0, x.z, z.z);
}

#include <Geometry/Passes/Pass_Vertex.hlsli>
