// Subspace Drive: warp lens vertex shader. The engine safe-zone vertex shader with one change: entity Scale > 0 sizes the
// sphere to Scale (x the model's 0.25), Scale < 0 keeps it at a fixed 4 m round the camera (first person). The pixel shader
// reads |Scale| x 0.25 as the protected reach (geometry nearer is the ship and stays untouched).
// Near lens, why: transparency is weighted blended OIT, weight (1 + z/200)^-8 clamped at 0.01. A lens hundreds of metres away
// loses against cockpit glass a metre away and the glass colour replaces the background (it went nearly black); at 4 m the
// lens and the glass weigh the same.
#define USE_CUSTOM_OBJECT_SPACE_TRANSFORM
// Template_features.hlsli must be the first included file in hlsl.
#include <Geometry/Template_Features.hlsli>

#include <Geometry/Materials/SafeZoneInputs.hlsli>

#include <Common/Frame.hlsli>
#include <Geometry/Template_Vertex.hlsli>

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

void __MaterialVertex(
    const in VertexRaw vertexRaw,
    const in VertexMaterialInput materialInput,
    const in SafeZoneFieldMaterial materialInstance,
    const in ColorScaleCustomData entityInstanceCustomData,
    const in EmptyCustomData instanceCustomData,
    const in EmptyCustomData globalCustomData,
    inout SafeZoneStageTransfer output)
{
    output.TexCoordClose = materialInput.TexCoord0 * materialInstance.UVScale + frac(Engine_.AnimationFrameTime * materialInstance.AnimationSpeed);
    output.TexCoordFar = materialInput.TexCoord0 * materialInstance.UVScaleFar + frac(Engine_.AnimationFrameTime * materialInstance.AnimationSpeedFar);
    output.NormalView = materialInput.NormalView;
    output.TangentView = float4(materialInput.TexCoord0, 0, 0);     // raw model uv: u around the travel axis, v bow -> stern
}

#include <Geometry/Passes/Pass_Vertex.hlsli>
