Shader "Custom/StylizedTerrain"
{
    // Procedural terrain surface: biome colour from vertex colours (blended per vertex by ProceduralBiomeChunk),
    // multi-scale noise variation, dirt and stratified rock on slopes, snow above the snow line, noise-derived micro
    // relief, lit with URP PBR (shadows, SSAO, additional lights, fog). Bare trampled ground (the base's clearing,
    // paths and patches, dirt slopes) takes a baked seamless soil tile when _GroundTextured = 1 (World.GroundTextures
    // sets it; Art/Blender/Terrain/GroundSoil.py bakes it; docs/MODELS.md "Земля").
    Properties
    {
        _GrassDeep ("Deep Green Grass", Color) = (0.18, 0.42, 0.12, 1)
        _GrassMid ("Lush Meadow Grass", Color) = (0.28, 0.56, 0.16, 1)
        _GrassLight ("Sunlit Grass", Color) = (0.44, 0.68, 0.22, 1)
        _FlowerYellow ("Dandelion Yellow", Color) = (0.95, 0.82, 0.22, 1)
        _FlowerBlue ("Cornflower Blue", Color) = (0.35, 0.65, 0.92, 1)
        _FlowerRed ("Poppy Red", Color) = (0.92, 0.22, 0.25, 1)
        _DirtColor ("Path Soil Color", Color) = (0.33, 0.27, 0.20, 1)
        _RockColor ("Cliff Rock Color", Color) = (0.43, 0.42, 0.40, 1)
        _SnowColor ("Snow Color", Color) = (0.86, 0.89, 0.93, 1)
        _SnowHeight ("Snow Line Height", Float) = 46
        _DetailStrength ("Micro Relief Strength", Range(0, 2)) = 0.9
        _FarMeadow ("Far Meadow Depth (clumps, tone, relief past the blades)", Range(0, 1)) = 1
        [NoScaleOffset] _GroundMap ("Trampled Soil (RGB albedo, A height)", 2D) = "grey" {}
        [NoScaleOffset] _GroundNormal ("Trampled Soil Normal", 2D) = "bump" {}
        [NoScaleOffset] _GroundORM ("Trampled Soil (R occlusion, G roughness, B grass mask)", 2D) = "white" {}
        _GroundTextured ("Baked Soil (0 procedural, 1 the textures)", Float) = 0
        _GroundTile ("Soil Tile Size (m)", Float) = 2
        _GroundTint ("Soil Tint", Color) = (1, 1, 1, 1)
    }

    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" "Queue"="Geometry" }
        LOD 300

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        CBUFFER_START(UnityPerMaterial)
            float4 _GrassDeep, _GrassMid, _GrassLight;
            float4 _FlowerYellow, _FlowerBlue, _FlowerRed;
            float4 _DirtColor, _RockColor, _SnowColor;
            float _SnowHeight, _DetailStrength;
            float _FarMeadow, _GroundTextured, _GroundTile;
            float4 _GroundTint;
        CBUFFER_END
        TEXTURE2D(_GroundMap); SAMPLER(sampler_GroundMap);
        TEXTURE2D(_GroundNormal);
        TEXTURE2D(_GroundORM);
        float _SurfaceDetailCut; // global, set by the graphics preset: 0 all fine detail, 1 none

        float hash21(float2 p)
        {
            p = frac(p * float2(234.34, 435.345));
            p += dot(p, p + 34.23);
            return frac(p.x * p.y);
        }

        float noise2D(float2 p)
        {
            float2 i = floor(p);
            float2 f = frac(p);
            f = f * f * (3.0 - 2.0 * f);
            float a = hash21(i);
            float b = hash21(i + float2(1.0, 0.0));
            float c = hash21(i + float2(0.0, 1.0));
            float d = hash21(i + float2(1.0, 1.0));
            return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
        }

        float fbm3(float2 p)
        {
            return noise2D(p) * 0.55 + noise2D(p * 2.07 + 13.1) * 0.30 + noise2D(p * 4.13 + 71.7) * 0.15;
        }

        // Real meadows are olive, not poster green: a little of the saturation off and a warmer cast (GrassBlades does the same)
        float3 Natural(float3 c) { float l = dot(c, float3(0.3, 0.59, 0.11)); return lerp(l.xxx, c, 0.84) * float3(1.03, 1.0, 0.92); }

        // Distance to the nearest jittered point (pebbles, stones)
        float Cells(float2 q)
        {
            float2 i = floor(q), f = frac(q);
            float d = 8.0;
            for (int y = -1; y <= 1; y++)
            for (int x = -1; x <= 1; x++)
            {
                float2 o = float2(x, y);
                float2 h = float2(hash21(i + o), hash21(i + o + 17.3));
                d = min(d, length(o + h * 0.8 + 0.1 - f));
            }
            return d;
        }

        float Ridge(float v, float width) { return 1.0 - smoothstep(0.0, width, abs(v * 2.0 - 1.0)); }

        // Detail of this period (metres) fades to its mean once a pixel covers half of it
        float Fade(float aa, float period) { return saturate(1.5 - 3.0 * aa / period); }

        float3 BumpNormal(float3 n, float3 pos, float h)
        {
            float3 dpdx = ddx(pos), dpdy = ddy(pos);
            float dhdx = ddx(h), dhdy = ddy(h);
            float3 r1 = cross(dpdy, n), r2 = cross(n, dpdx);
            float det = dot(dpdx, r1);
            float3 grad = sign(det) * (dhdx * r1 + dhdy * r2);
            return normalize(abs(det) * n - grad);
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode"="UniversalForward" }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float4 color : COLOR;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float4 vertexColor : COLOR;
                float fogFactor : TEXCOORD2;
            };

            Varyings vert(Attributes input)
            {
                Varyings output = (Varyings)0;
                float3 worldPos = TransformObjectToWorld(input.positionOS.xyz);
                output.positionWS = worldPos;
                output.positionCS = TransformWorldToHClip(worldPos);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                output.vertexColor = input.color;
                output.fogFactor = ComputeFogFactor(output.positionCS.z);
                return output;
            }

            float microHeight(float2 uv)
            {
                return noise2D(uv * 1.3) * 0.6 + noise2D(uv * 4.1 + 5.3) * 0.3 + noise2D(uv * 11.0 + 2.1) * 0.1;
            }

            half4 frag(Varyings input) : SV_Target
            {
                float3 P = input.positionWS;
                float2 uv = P.xz;
                float3 N = normalize(input.normalWS);
                float camDist = distance(_WorldSpaceCameraPos.xyz, P);
                float detailFade = 1.0 - smoothstep(25.0, 110.0, camDist);

                // ---- Noise fields at several scales
                float m1 = fbm3(uv * 0.012);                     // regional tone
                float m2 = fbm3(uv * 0.05 + float2(31.7, 7.3));  // patches (dry grass, dirt)
                float m3 = noise2D(uv * 0.33 + float2(5.1, 9.9)); // clumps
                float m4 = noise2D(uv * 2.6 + float2(1.7, 3.3)); // fine speckle

                // ---- Grass: biome colour (vertex colour), white vertex colour = fall back to material colours
                // The biome colour is written as an sRGB colour (ProceduralBiomeChunk.GetBlendedBiomeColor) and vertex colours
                // are not converted in a linear project, as material colours are: read raw, the ground was a pale khaki under
                // blades of the same colour taken as a material colour (GrassBlades' _BiomeTint), and the field's edge showed.
                float3 vc = input.vertexColor.rgb;
                float3 vcLinear = vc * (vc * (vc * 0.305306011 + 0.682171111) + 0.012522878); // sRGB -> linear
                float isWhite = step(2.9, vc.r + vc.g + vc.b);
                float3 materialGrass = lerp(_GrassDeep.rgb, _GrassMid.rgb, m1);
                float3 biome = lerp(vcLinear, materialGrass, isWhite);

                float aa = length(fwidth(uv));
                float keep = 1.0 - _SurfaceDetailCut;
                float fade9 = Fade(aa, 0.11) * keep, fade31 = Fade(aa, 0.032) * saturate(keep * 2.0 - 1.0), fade95 = Fade(aa, 0.011) * saturate(keep * 2.0 - 1.0);
                // (each finer layer only where it is still bigger than a pixel: most of the ground on screen is far)
                float f1 = 0.5, f2 = 0.5, f3 = 0.5;
                UNITY_BRANCH if (fade9 > 0.0)
                {
                    f1 = lerp(0.5, noise2D(uv * 9.0 + float2(3.1, 0.7)), fade9);
                    UNITY_BRANCH if (fade31 > 0.0)
                    {
                        f2 = lerp(0.5, noise2D(uv * 31.0 + float2(7.7, 2.2)), fade31);
                        UNITY_BRANCH if (fade95 > 0.0) f3 = lerp(0.5, noise2D(uv * 95.0 + float2(1.3, 5.5)), fade95);
                    }
                }
                float3 grass = Natural(biome) * lerp(0.78, 1.10, m1);
                float dry = smoothstep(0.52, 0.78, m2);
                grass = lerp(grass, grass * float3(1.16, 1.07, 0.80), dry * 0.45);   // sun-dried yellowish patches
                grass *= lerp(0.86, 1.08, m3);
                grass *= lerp(1.0, lerp(0.80, 1.14, m4), detailFade);              // blade speckle up close
                // Up close: tufts and gaps, soil between the tufts, straw and last year's dead blades
                grass *= lerp(0.82, 1.1, f1) * lerp(0.86, 1.1, f2) * lerp(0.88, 1.08, f3);
                float soilShows = smoothstep(0.66, 0.88, f1 * 0.55 + f2 * 0.45) * fade31;
                float straw = smoothstep(0.72, 0.92, f3 * 0.6 + f2 * 0.4) * fade31;
                grass = lerp(grass, float3(0.52, 0.47, 0.30) * lerp(0.8, 1.1, f3), straw * 0.2);

                // Sparse wildflowers up close
                float flowers = detailFade > 0.0 ? smoothstep(0.80, 0.93, m3 * noise2D(uv * 1.7 + 4.4)) * detailFade : 0.0;
                float flowerPick = hash21(floor(uv * 1.7));
                float3 flowerCol = flowerPick < 0.45 ? _FlowerYellow.rgb : (flowerPick < 0.75 ? _FlowerBlue.rgb : _FlowerRed.rgb);
                grass = lerp(grass, flowerCol * 0.85, flowers * 0.6);

                // ---- Far meadow: past the blades (they end at ~38 m) the ground alone is the meadow, and a flat even
                // carpet read pale and flat: a mosaic of deeper and sun-dried patches (big enough to last to the
                // horizon), tufted clumps nearer, the blades' deeper tone, gentle swells that catch the light
                float farW = smoothstep(30.0, 90.0, camDist) * _FarMeadow * saturate((biome.g - max(biome.r, biome.b)) * 16.0);
                float hFar = 0.0;
                UNITY_BRANCH if (farW > 0.001)
                {
                    float mosaic = noise2D(uv * 0.07 + float2(4.1, 2.6)) * 0.55 + lerp(0.5, noise2D(uv * 0.19 + float2(9.3, 3.7)), Fade(aa, 10.0)) * 0.45;
                    float clump = lerp(0.5, noise2D(uv * 0.45 + float2(2.3, 8.1)), Fade(aa, 4.0)) * 0.6
                                + lerp(0.5, noise2D(uv * 1.3 + float2(6.6, 1.2)), Fade(aa, 1.5)) * 0.4;
                    grass *= lerp(1.0, lerp(0.58, 1.12, mosaic) * lerp(0.80, 1.10, clump), farW);
                    grass = lerp(grass, grass * float3(1.12, 1.04, 0.72), smoothstep(0.62, 0.85, mosaic) * 0.65 * farW); // sun-dried
                    float gl = dot(grass, float3(0.3, 0.59, 0.11));
                    grass = lerp(grass, lerp(gl.xxx, grass, 1.3) * 0.9, farW);
                    hFar = (noise2D(uv * 0.04 + 7.7) * 0.5 + lerp(0.5, noise2D(uv * 0.11 + 1.9), Fade(aa, 18.0)) * 0.3
                          + lerp(0.5, noise2D(uv * 0.35 + 4.2), Fade(aa, 6.0)) * 0.2) * 1.4 * farW;
                }

                // ---- Where the ground is bare: paths and patches, slopes, rock, the camp's clearing
                float slope = 1.0 - saturate(N.y);
                float dirtPatch = smoothstep(0.66, 0.80, m2 * 0.65 + m3 * 0.35) * 0.7;
                float dirtSlope = smoothstep(0.14, 0.28, slope + (m3 - 0.5) * 0.12);
                float alpine = smoothstep(24.0, 60.0, P.y);                          // mountains show bare rock sooner
                float rockSlope = smoothstep(lerp(0.30, 0.14, alpine), lerp(0.46, 0.28, alpine), slope + (m4 - 0.5) * 0.10);
                float distFromCamp = length(uv - float2(1.5, 3.5));
                float campDirt = 1.0 - smoothstep(1.8, 5.5, distFromCamp + (m3 - 0.5) * 1.5);
                float soil = max(max(dirtPatch, dirtSlope), max(campDirt, soilShows)) * (1.0 - rockSlope);

                // ---- Dirt: clods, pebbles and stones, cracks where it dried (only where soil shows: not on the open meadow)
                float3 dirt = _DirtColor.rgb * lerp(0.80, 1.15, m3) * lerp(0.92, 1.06, m4) * lerp(0.85, 1.1, f1) * lerp(0.9, 1.08, f3);
                float pebble = 0.0, stone = 0.0, crack = 0.0;
                bool textured = _GroundTextured > 0.5;
                UNITY_BRANCH if (!textured && soil > 0.01 && fade9 > 0.0)
                {
                    stone = (1.0 - smoothstep(0.08, 0.22, Cells(uv * 3.0 + 9.0))) * fade9;
                    UNITY_BRANCH if (fade31 > 0.0)
                    {
                        pebble = (1.0 - smoothstep(0.12, 0.3, Cells(uv * 16.0))) * fade31;
                        crack = Ridge(noise2D(uv * 5.0 + 2.0), 0.08) * smoothstep(0.5, 0.75, m2) * fade31;
                    }
                    dirt = lerp(dirt, float3(0.52, 0.49, 0.45) * lerp(0.75, 1.1, f2), max(pebble * 0.8, stone * 0.9));
                    dirt *= 1.0 - crack * 0.4;
                }
                grass = lerp(grass, dirt * 0.85, soilShows * 0.3);

                // ---- Rock: strata, grain on the face's own plane (the view from above stretched it into streaks down a
                // cliff), lichen; only on rock
                float strata = 0.0, rockGrain = 0.0;
                float3 rock = _RockColor.rgb;
                UNITY_BRANCH if (rockSlope > 0.001)
                {
                    strata = noise2D(float2((uv.x + uv.y) * 0.21, P.y * 1.9)) * 0.6 + noise2D(float2(uv.x * 0.9 - uv.y * 0.7, P.y * 6.0)) * 0.4;
                    rock = _RockColor.rgb * lerp(0.70, 1.18, strata) * lerp(0.88, 1.08, m4) * lerp(0.86, 1.08, f1) * lerp(0.92, 1.06, f2);
                    float2 rq = abs(N.y) > 0.75 ? uv : (abs(N.x) > abs(N.z) ? float2(P.z, P.y) : float2(P.x, P.y));
                    rockGrain = noise2D(rq * 1.1 + 3.0) * 0.5 + noise2D(rq * 3.3 + 8.0) * 0.3 + noise2D(rq * 9.0) * 0.2; // (drawn cracks looked like scribbles)
                    float lichen = smoothstep(0.7, 0.86, noise2D(rq * 2.2 + 1.3) * 0.6 + noise2D(rq * 6.0) * 0.4) * smoothstep(0.35, 0.65, noise2D(rq * 0.4));
                    rock = lerp(rock, float3(0.58, 0.6, 0.45), lichen * 0.3);
                    rock *= lerp(0.85, 1.08, rockGrain);
                    rock = lerp(rock, rock * float3(0.92, 1.0, 0.90), smoothstep(0.4, 0.8, m2) * 0.5); // lichen tint
                }

                // ---- Baked trampled soil: gravel, cracks, straw; grass rosettes at the edges (mask above the trampling)
                float trample = saturate(max(max(dirtPatch / 0.7, dirtSlope), campDirt));
                float soilAmt = 0.0, blades = 0.0;
                half4 sBC = half4(0.5, 0.5, 0.5, 0.5), sORM = half4(1, 0.9, 0, 1);
                half3 sN = half3(0, 0, 1);
                float3 bladeCol = grass;
                UNITY_BRANCH if (textured && trample > 0.01)
                {
                    float2 tuv = uv / _GroundTile;
                    sBC = SAMPLE_TEXTURE2D(_GroundMap, sampler_GroundMap, tuv);
                    sORM = SAMPLE_TEXTURE2D(_GroundORM, sampler_GroundMap, tuv);
                    sN = UnpackNormal(SAMPLE_TEXTURE2D(_GroundNormal, sampler_GroundMap, tuv));
                    UNITY_BRANCH if (detailFade > 0.0 && keep > 0.5)
                    {
                        // A second copy, turned 37 degrees and shifted, over about half the ground: no grid of repeats
                        const float c = 0.7986, s = 0.6018;
                        float2 tuvB = float2(c * tuv.x - s * tuv.y, s * tuv.x + c * tuv.y) + float2(0.37, 0.61);
                        half4 bB = SAMPLE_TEXTURE2D(_GroundMap, sampler_GroundMap, tuvB);
                        half4 oB = SAMPLE_TEXTURE2D(_GroundORM, sampler_GroundMap, tuvB);
                        half3 nB = UnpackNormal(SAMPLE_TEXTURE2D(_GroundNormal, sampler_GroundMap, tuvB));
                        nB.xy = half2(c * nB.x + s * nB.y, -s * nB.x + c * nB.y); // back into the first copy's frame
                        float wB = saturate((noise2D(uv * 0.23 + 3.7) - 0.5) * 3.0 + (bB.a - sBC.a) * 2.0 + 0.5) * detailFade;
                        sBC = lerp(sBC, bB, wB);
                        sORM = lerp(sORM, oB, wB);
                        sN = normalize(lerp(sN, nB, wB));
                    }
                    // worn through first on the raised ground; the rosettes whose mask beats the trampling stay
                    // (and a ragged edge: tongues of soil into the grass, islands of grass left in the soil)
                    float rag = (noise2D(uv * 0.9 + float2(8.8, 1.4)) - 0.5) * 0.45 + (f1 - 0.5) * 0.3;
                    soilAmt = saturate((trample - 0.12 + (sBC.a - 0.5) * 0.35 + rag * saturate(1.6 - trample * 1.6)) / 0.3);
                    blades = smoothstep(0.0, 0.06, sORM.b - trample * 1.1 + 0.03) * step(0.02, sORM.b) * soilAmt;
                    bladeCol = grass * lerp(0.78, 1.12, frac(sORM.b * 23.0)) * float3(1.02, 1.0, 0.9);
                    dirt = sBC.rgb * _GroundTint.rgb * lerp(0.9, 1.08, m3);
                }

                float3 albedo = textured ? lerp(lerp(grass, dirt, soilAmt), bladeCol, blades) : lerp(grass, dirt, max(dirtPatch, dirtSlope));
                albedo = lerp(albedo, rock, rockSlope);

                // ---- Snow on flatter ground above a noisy snow line
                float snowLine = _SnowHeight + (m1 - 0.5) * 14.0;
                float snow = smoothstep(snowLine, snowLine + 7.0, P.y) * (1.0 - smoothstep(0.22, 0.42, slope));
                albedo = lerp(albedo, _SnowColor.rgb * lerp(0.92, 1.03, m4), snow);

                // ---- Base camp trampled clearing around the campfire
                if (!textured) albedo = lerp(albedo, _DirtColor.rgb * 0.9, campDirt * 0.8);

                // ---- Micro relief: perturb the normal with the gradient of a small-scale height field
                float reliefAmt = _DetailStrength * detailFade * lerp(0.35, 1.0, max(rockSlope, dirtSlope)) * (1.0 - snow * 0.6);
                float bare = max(max(dirtPatch, dirtSlope), max(rockSlope, campDirt));
                float h = microHeight(uv) * 0.012                                          // hummocks
                        + (f1 * 0.006 + f2 * 0.002) * lerp(1.0, 0.5, bare)                   // tufts, clods
                        + (pebble * 0.004 + stone * 0.025 - crack * 0.004) * (bare * (1.0 - rockSlope))
                        + (strata * 0.03 + rockGrain * 0.06) * rockSlope;                  // ledges and cracks in rock
                float3 Nd = BumpNormal(N, P, h * reliefAmt * 2.0 + hFar);
                UNITY_BRANCH if (soilAmt > 0.0)
                {
                    // the soil tile's normal: u along world +X, v along world +Z
                    float3 tW = normalize(float3(1, 0, 0) - Nd * Nd.x);
                    float3 bW = cross(tW, Nd);
                    float3 Ns = normalize(tW * sN.x + bW * sN.y + Nd * sN.z);
                    Nd = normalize(lerp(Nd, Ns, soilAmt * (1.0 - blades * 0.7) * (1.0 - rockSlope) * (1.0 - snow)));
                }

                // ---- URP PBR lighting
                InputData inputData = (InputData)0;
                inputData.positionWS = P;
                inputData.positionCS = input.positionCS;
                inputData.normalWS = Nd;
                inputData.viewDirectionWS = GetWorldSpaceNormalizeViewDir(P);
                inputData.shadowCoord = TransformWorldToShadowCoord(P);
                inputData.fogCoord = input.fogFactor;
                inputData.bakedGI = SampleSH(Nd);
                inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
                inputData.shadowMask = half4(1, 1, 1, 1);

                SurfaceData surface = (SurfaceData)0;
                surface.albedo = albedo;
                surface.metallic = 0.0;
                surface.specular = half3(0, 0, 0);
                // Grass ground is matte (no sky sheen: seen low across a meadow it greyed the ground under the blades); dirt a little, rock and snow more
                float soilCover = soilAmt * (1.0 - blades) * (1.0 - rockSlope) * (1.0 - snow);
                surface.smoothness = lerp(lerp(lerp(lerp(0.0, 0.08, max(bare, soilShows)), (1.0 - sORM.g) * 0.6, soilCover), 0.18, rockSlope), 0.38, snow);
                surface.occlusion = lerp(lerp(0.82, 1.0, m3) * lerp(0.8, 1.0, f1) * (1.0 - crack * 0.3), sORM.r, soilCover);
                surface.alpha = 1.0;
                surface.normalTS = half3(0, 0, 1);

                half4 color = UniversalFragmentPBR(inputData, surface);
                color.rgb = MixFog(color.rgb, inputData.fogCoord);
                return half4(color.rgb, 1.0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }

            ZWrite On
            ZTest LEqual
            ColorMask 0

            HLSLPROGRAM
            #pragma vertex ShadowPassVertex
            #pragma fragment ShadowPassFragment
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; };
            struct Varyings { float4 positionCS : SV_POSITION; };

            float3 _LightDirection;

            Varyings ShadowPassVertex(Attributes input)
            {
                Varyings output;
                float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
                float3 normalWS = TransformObjectToWorldNormal(input.normalOS);
                output.positionCS = TransformWorldToHClip(ApplyShadowBias(positionWS, normalWS, _LightDirection));
                return output;
            }

            half4 ShadowPassFragment(Varyings input) : SV_TARGET { return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode"="DepthOnly" }
            ZWrite On
            ColorMask R

            HLSLPROGRAM
            #pragma vertex DepthVert
            #pragma fragment DepthFrag

            struct Attributes { float4 positionOS : POSITION; };
            struct Varyings { float4 positionCS : SV_POSITION; };

            Varyings DepthVert(Attributes input)
            {
                Varyings o;
                o.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                return o;
            }
            half DepthFrag(Varyings input) : SV_Target { return input.positionCS.z; }
            ENDHLSL
        }

        Pass
        {
            // Needed so SSAO (DepthNormals source) sees the terrain.
            Name "DepthNormals"
            Tags { "LightMode"="DepthNormals" }
            ZWrite On

            HLSLPROGRAM
            #pragma vertex DepthNormalsVert
            #pragma fragment DepthNormalsFrag
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT

            struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; };
            struct Varyings { float4 positionCS : SV_POSITION; float3 normalWS : TEXCOORD0; };

            Varyings DepthNormalsVert(Attributes input)
            {
                Varyings o;
                o.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                o.normalWS = TransformObjectToWorldNormal(input.normalOS);
                return o;
            }

            half4 DepthNormalsFrag(Varyings input) : SV_Target
            {
                float3 n = NormalizeNormalPerPixel(input.normalWS);
                #if defined(_GBUFFER_NORMALS_OCT)
                    float2 octNormalWS = PackNormalOctQuadEncode(n);
                    float2 remappedOctNormalWS = saturate(octNormalWS * 0.5 + 0.5);
                    return half4(PackFloat2To888(remappedOctNormalWS), 0.0);
                #else
                    return half4(n, 0.0);
                #endif
            }
            ENDHLSL
        }
    }
    FallBack "Universal Render Pipeline/Lit"
}
