using System.Runtime.InteropServices;
using TMPro;
using UnityEngine;

namespace AllIn1Assets.AllIn1TextShader
{
	// Fills the per quad data of a finished mesh, called by TextMeshHandler right before the mesh reaches TMP or the GPU.
	// False when nothing was written (the text draws with another shader), so nothing is uploaded either
	public interface IQuadDataWriter
	{
		bool WriteQuadData(QuadDataTarget target, TMP_TextInfo textInfo);
	}

	// Where a finished mesh's quad data goes: the mesh cache's buffers, or TMP's own arrays for a text drawn as TMP made it (TextMeshHandler).
	// Every array is at least as long as vertices
	public struct QuadDataTarget
	{
		// The finished positions, read only
		public Vector3[] vertices;
		// TMP's uv1, named as TMP names it
		public Vector2[] uvs2;
		public Vector4[] uvChannel2;
		public Vector4[] uvChannel3;
		public Vector3[] normals;
		public Vector4[] tangents;
		// The finished colours, cleared where no quad owns the vertex
		public Color32[] colors;
		// Extrude's back copies, none on TMP's own arrays
		public int backFirstVertex;
		public int backVertexCount;

		public bool Fits()
		{
			if (vertices == null || vertices.Length == 0) { return false; }

			int count = vertices.Length;
			return uvs2 != null && uvs2.Length >= count && uvChannel2 != null && uvChannel2.Length >= count && uvChannel3 != null && uvChannel3.Length >= count &&
				normals != null && normals.Length >= count && tangents != null && tangents.Length >= count && colors != null && colors.Length >= count;
		}
	}

	// One quad to write, gathered from TMP's character list (which only managed code can read) for TextQuadData.WriteQuads
	public struct QuadInput
	{
		public int bottomLeftIndex;
		public int kind;
		public float timingSeed;
		public int glyphX;
		public int glyphY;
		public int glyphWidth;
		public int glyphHeight;
	}

	// What every quad of a text shares
	public struct QuadTextValues
	{
		public Vector2 rectSize;
		public Vector2 bottomLeft;
		public float emSize;
		public int extraPadding;
	}

	// The per quad data the text shader reads off the mesh instead of the material (QuadData in AllIn1TextShader_CommonStructs.hlsl),
	// so texts that share a material batch and a still text costs nothing per frame:
	//	uv1.x	bits: corner (2), kind (3), extra padding (1), timing seed (8), glyph angle (10), exact in a float below 2^24
	//	uv2		glyph rect x + width * 8192, y + height * 8192 (atlas texels), rect size
	//	uv3		position from the rect's bottom left, quad width and height (two halves in one float), glyph center x
	//	tangent	(1, 0, 0, em size) and normal (0, 1, 0): uGUI's batching turns them into the rect's axes in canvas space
	// WriteQuads is compiled by Burst when the package is in the project (ALLIN1TEXT_BURST), and runs as plain C# otherwise
#if ALLIN1TEXT_BURST
	[Unity.Burst.BurstCompile]
#endif
	public static unsafe class TextQuadData
	{
		// 1 glyph, 2 underline or strikethrough slice, 3 mark slice. Extrude's back copy of a quad is its kind plus BACK_OFFSET
		public const int KIND_GLYPH = 1;
		public const int KIND_LINE = 2;
		public const int KIND_MARK = 3;
		public const int KIND_BACK_OFFSET = 3;

		// A glyph rect packs x (up to 8191) with width (up to 2047), and y with height, into one exact float each
		public const float GLYPH_SIZE_STRIDE = 8192f;
		public const int MAX_GLYPH_POSITION = 8191;
		public const int MAX_GLYPH_SIZE = 2047;

		private const int SEED_STEPS = 256;
		private const float SEED_RANGE = 100f;
		private const int ANGLE_STEPS = 1024;
		private const int SEED_SHIFT = 6;
		private const int ANGLE_SHIFT = 14;
		// The smallest normal half: the high half of a packed pair stays a normal float, which no GPU flushes
		private const float MIN_HIGH_HALF = 6.2e-5f;

		// Writes every gathered quad, then forgets the seed of every vertex no quad owns any more, so a letter that comes back later draws a new one.
		// Its colour goes clear too: TMP folds a leftover or hidden quad to a point but keeps its colour, and the shader's margins grow it into a dot.
		// The caller pins the arrays and has checked them against the target (QuadDataTarget.Fits) and every quad against the vertex count
#if ALLIN1TEXT_BURST
		[Unity.Burst.BurstCompile(CompileSynchronously = true)]
#endif
		public static void WriteQuads(QuadInput* quads, int quadCount, ref QuadTextValues text, int vertexCount, Vector3* vertices, Vector2* uvs2,
			Vector4* uvChannel2, Vector4* uvChannel3, Vector3* normals, Vector4* tangents, Color32* colors, float* timingSeeds, byte* ownedVertices)
		{
			for (int i = 0; i < vertexCount; i++)
			{
				ownedVertices[i] = 0;
			}

			Vector4 rectAxisX = new Vector4(1f, 0f, 0f, text.emSize);
			Vector3 rectAxisY = new Vector3(0f, 1f, 0f);
			bool extraPadding = text.extraPadding != 0;

			for (int q = 0; q < quadCount; q++)
			{
				QuadInput quad = quads[q];
				int first = quad.bottomLeftIndex;

				Vector3 bottomLeftRS = vertices[first];
				Vector3 topLeftRS = vertices[first + 1];
				Vector3 topRightRS = vertices[first + 2];
				Vector3 bottomRightRS = vertices[first + 3];

				// Edge lengths so the size survives rotation, and the bottom edge's direction so the shader grows the quad along the glyph's own axes
				Vector3 rightEdge = bottomRightRS - bottomLeftRS;
				float quadWidth = rightEdge.magnitude;
				float quadHeight = (topLeftRS - bottomLeftRS).magnitude;

				uint bits = PackBits(quad.kind, extraPadding, quad.timingSeed, rightEdge, quadWidth);
				Vector4 glyph = new Vector4(PackGlyphAxis(quad.glyphX, quad.glyphWidth), PackGlyphAxis(quad.glyphY, quad.glyphHeight), text.rectSize.x, text.rectSize.y);
				float quadSize = PackHalf2(quadWidth, quadHeight);
				float centerX = (bottomLeftRS.x + topRightRS.x) * 0.5f;

				for (int corner = 0; corner < 4; corner++)
				{
					int index = first + corner;
					Vector3 position = vertices[index];

					uvs2[index].x = WithCorner(bits, corner);
					uvChannel2[index] = glyph;
					uvChannel3[index] = new Vector4(position.x - text.bottomLeft.x, position.y - text.bottomLeft.y, quadSize, centerX);
					tangents[index] = rectAxisX;
					normals[index] = rectAxisY;

					timingSeeds[index] = quad.timingSeed;
					ownedVertices[index] = 1;
				}
			}

			for (int i = 0; i < vertexCount; i++)
			{
				if (ownedVertices[i] == 0)
				{
					timingSeeds[i] = 0f;
					colors[i] = default;
				}
			}
		}

		// Every bit but the corner, which each of the quad's four vertices adds
		public static uint PackBits(int kind, bool extraPadding, float timingSeed, Vector3 rightEdge, float quadWidth)
		{
			uint res = (uint)kind << 2;
			res |= extraPadding ? 1u << 5 : 0u;
			res |= SeedStep(timingSeed) << SEED_SHIFT;
			res |= AngleStep(rightEdge, quadWidth) << ANGLE_SHIFT;
			return res;
		}

		public static float WithCorner(uint bits, int corner)
		{
			return bits | (uint)corner;
		}

		// A text layer with its own timing seed keeps the main text's quad data but its own seed
		public static float ReplaceSeed(float packed, float timingSeed)
		{
			uint bits = (uint)packed;
			bits = (bits & ~(255u << SEED_SHIFT)) | (SeedStep(timingSeed) << SEED_SHIFT);
			return bits;
		}

		private static uint SeedStep(float timingSeed)
		{
			return (uint)Mathf.Clamp((int)(timingSeed / SEED_RANGE * SEED_STEPS), 0, SEED_STEPS - 1);
		}

		// The glyph's right axis in rect space; a straight glyph lands exactly on the middle step, which the shader reads as (1, 0).
		// Most glyphs are straight, so they skip the arctangent
		private static uint AngleStep(Vector3 rightEdge, float quadWidth)
		{
			if (quadWidth <= 0.00001f || (rightEdge.y == 0f && rightEdge.x > 0f)) { return ANGLE_STEPS / 2; }

			float angle = Mathf.Atan2(rightEdge.y, rightEdge.x);
			int step = Mathf.RoundToInt((angle + Mathf.PI) / (2f * Mathf.PI) * ANGLE_STEPS);
			return (uint)(step & (ANGLE_STEPS - 1));
		}

		public static float PackGlyphAxis(int position, int size)
		{
			return Mathf.Clamp(position, 0, MAX_GLYPH_POSITION) + Mathf.Clamp(size, 0, MAX_GLYPH_SIZE) * GLYPH_SIZE_STRIDE;
		}

		public static float PackHalf2(float low, float high)
		{
			uint bits = (FloatToHalfBits(Mathf.Max(high, MIN_HIGH_HALF)) << 16) | FloatToHalfBits(low);
			FloatBits res = new FloatBits { uintValue = bits };
			return res.floatValue;
		}

		// A positive size as half bits, rounded to nearest, in managed code (Mathf.FloatToHalf is a native call per value). Below the
		// smallest normal half it is 0 and above the largest it clamps, which the shader's HalfBitsToFloat reads back the same way
		private static uint FloatToHalfBits(float value)
		{
			uint bits = new FloatBits { floatValue = value }.uintValue & 0x7FFFFFFFu;
			int exponent = (int)(bits >> 23) - 127 + 15;
			if (exponent <= 0) { return 0u; }
			if (exponent >= 31) { return 0x7BFFu; }

			uint res = ((uint)exponent << 10) | ((bits & 0x7FFFFFu) >> 13);
			// The dropped bits round up from their top bit; a carry into the exponent is still the right half
			if ((bits & 0x1000u) != 0u) { res++; }
			return res > 0x7BFFu ? 0x7BFFu : res;
		}

		[StructLayout(LayoutKind.Explicit)]
		private struct FloatBits
		{
			[FieldOffset(0)] public float floatValue;
			[FieldOffset(0)] public uint uintValue;
		}
	}
}
