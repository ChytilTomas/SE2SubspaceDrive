// Subspace Drive: warp lens vertex shader. The engine safe-zone vertex shader with two changes:
//   - entity Scale > 0 sizes the sphere to Scale (x the model's 0.25), Scale < 0 keeps it at a fixed 4 m round the camera (first
//     person). The pixel shader reads |Scale| x 0.25 as the protected reach (geometry nearer is the ship and stays untouched);
//   - the entity stands at the centre of the travelling assembly (WarpBubble), but the sphere is drawn round the camera: the
//     camera-space transform takes the entity's origin off again. That origin (the assembly centre in view space) and the travel
//     axis (model +Z, the bow) go to the pixel shader in slots it does not otherwise use, so the space round the ship can be bent
//     about the ship itself (gravitational tear, standing lens, shock wave), wherever the camera is.
// Near lens, why: transparency is weighted blended OIT, weight (1 + z/200)^-8 clamped at 0.01. A lens hundreds of metres away
// loses against cockpit glass a metre away and the glass colour replaces the background (it went nearly black); at 4 m the
// lens and the glass weigh the same.
#define USE_CUSTOM_OBJECT_SPACE_TRANSFORM
#define USE_CUSTOM_CAMERA_SPACE_TRANSFORM
// Template_features.hlsli must be the first included file in hlsl.
#include <Geometry/Template_Features.hlsli>

#include <Geometry/Materials/SafeZoneInputs.hlsli>

#include <Common/Frame.hlsli>
#include <Geometry/Template_Vertex.hlsli>

// The entity origin (the assembly centre) in view space, written by the camera-space transform of this vertex (the current frame's
// call comes last) and read by __MaterialVertex.
static float3 LensOrigin = float3(0, 0, 0);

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
    float scale = entityInstanceCustomData.Scale > 0 ? entityInstanceCustomData.Scale : 16.0;
    return float4(positionObjectSpace.xyz * scale, positionObjectSpace.w);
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
    LensOrigin = origin;
    return float4(positionCameraSpace.xyz - origin * positionCameraSpace.w, positionCameraSpace.w);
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
    float3 bow = normalize(mul(float3(0, 0, 1), materialInput.ObjectToViewSpace3x3));
    output.TexCoordClose = bow.xy;                   // the pixel shader reads no close texture: the travel axis in view space ...
    // The ship's side axis (model +X) in view space: TexCoordFar.xy and TangentView.w. The Subspace Breach is laid out in the
    // ship's own frame with it (roll-stable: the pattern does not turn with the camera). The wave uv this slot used to carry is
    // rebuilt in the pixel shader from the raw uv (LensWaveUV).
    float3 side = normalize(mul(float3(1, 0, 0), materialInput.ObjectToViewSpace3x3));
    output.TexCoordFar = side.xy;
    output.NormalView = LensOrigin;                  // ... and no normal: the assembly centre in view space
    output.TangentView = float4(materialInput.TexCoord0, bow.z, side.z);     // raw model uv: u around the travel axis, v bow -> stern
}

#include <Geometry/Passes/Pass_Vertex.hlsli>
