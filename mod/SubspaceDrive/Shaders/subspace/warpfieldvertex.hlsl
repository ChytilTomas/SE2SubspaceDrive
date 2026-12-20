// Subspace Drive: warp field vertex shader. The engine safe-zone vertex shader, except that the tangent slot carries the
// raw model uv (the field pixel shader uses no tangent frame): v runs bow -> stern, for the pole fade and the broad waves.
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
    return float4(positionObjectSpace.xyz * entityInstanceCustomData.Scale, positionObjectSpace.w);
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
    output.TangentView = float4(materialInput.TexCoord0, 0, 0);
}

#include <Geometry/Passes/Pass_Vertex.hlsli>
