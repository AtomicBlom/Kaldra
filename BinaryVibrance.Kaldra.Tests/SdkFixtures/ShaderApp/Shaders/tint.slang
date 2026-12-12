// A fragment shader whose red is FIXTURE_TINT, which the include directory's fixture_tint.module.slang defines, so its
// compiled form shows which include directory it was compiled against. SdkShaderTests writes those directories.

#include "fixture_tint.module.slang"

[shader("fragment")]
float4 fragmentMain() : SV_Target
{
	return float4(FIXTURE_TINT, 0.0, 0.0, 1.0);
}
