using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace AllIn1Assets.AllIn1TextShader
{
	public class TextMeshHandler
	{
		private const string TAG = "TextMeshHandler";

		private MeshCache meshCache;

		public TMP_Text tmpText;

		// The text layers, which draw this text's finished mesh with their own materials
		private readonly List<TextLayerGraphic> layers = new List<TextLayerGraphic>();

		public TextMeshHandler parentMeshHandler;

		// Set by the typewriter so a fresh snapshot can be re-dressed with the live effect state
		public System.Action reapplyEffects;

		// Optional final placement (the spline); runs after the effects on every write-back
		public ITextLayoutStage layoutStage;

		// Optional deformation of the finished layout (the warp); runs after the layout stage
		public ITextOutputModifier outputModifier;

		private bool snapshotTakenByTMP;

		// Underline, strikethrough and mark slices of the main text, rebuilt on every TMP regeneration
		public readonly TextDecorationBuilder decorations = new TextDecorationBuilder();
		// Extrude's back copies of the glyph and slice quads, rebuilt with the slices
		public readonly TextBackQuads backQuads = new TextBackQuads();
		// The slices' UVs reach the mesh with TMP's own upload after the hook; a snapshot taken without the hook has to send them itself
		private bool uvUploadPending;

		// Set by the material configurator: writes the per quad data the text shader reads (TextQuadData) into every finished mesh. TMP's own shaders read uv1 as face texture mapping
		public IQuadDataWriter quadDataWriter;
		// Whether the last finished mesh got quad data, which is what gets uploaded with it
		private bool quadDataWritten;

		// A text drawn as TMP made it (DrawsTMPMeshAsIs) skips the snapshot: its quad data goes straight into TMP's arrays, and the cache is
		// taken from them only when something reads it (EnsureCache)
		private bool cacheOutOfDate;
		private Vector4[] asIsUvChannel2 = new Vector4[0];
		private Vector4[] asIsUvChannel3 = new Vector4[0];

		// Bumped every time the output buffers change, so consumers can skip work while the mesh is still
		public int OutputVersion { get; private set; }

		// Bumped on every relayout snapshot, when the vertex count, the UVs and the triangles may have changed too
		public int LayoutVersion { get; private set; }

		public TextMeshHandler(TMP_Text tmpText)
		{
			this.tmpText = tmpText;

			Init();
		}

		public void SetLayer(int index, TextLayerGraphic layer)
		{
			while (layers.Count <= index)
			{
				layers.Add(null);
			}

			layers[index] = layer;
			layer.SetSource(this);
		}

		public void ClearLayers()
		{
			layers.Clear();
		}

		// No layout here: the text's next relayout writes its data (the configurator forces one only for a text already drawn), and the cache's
		// first reader takes the snapshot (EnsureCache). Laying the text out here cost a second full layout for every text created
		public void Init()
		{
			meshCache = new MeshCache();
			cacheOutOfDate = true;
		}

		public void UpdateTMPMesh()
		{
			tmpText.ForceMeshUpdate(true, true);
		}

		// Finishes the frame's mesh and uploads it. The other way a mesh reaches TMP is the relayout callback below, which finishes it the same way and lets TMP upload
		public void WriteChanges()
		{
			// TMP clears the mesh of an empty text without the relayout callback, so the cache still holds the previous text and must not bring it back
			if (tmpText == null || tmpText.textInfo == null || tmpText.textInfo.characterCount == 0) { return; }

			EnsureCache();
			FinishOutput();

			// The rect axes only change with a relayout, which a snapshot taken here without TMP's upload is
			bool quadData = UploadQuadData(tmpText.textInfo, uvUploadPending);
			meshCache.WriteBackTo(tmpText, uvUploadPending || quadData);
			uvUploadPending = false;

			MirrorToLayers();
		}

		private void MirrorToLayers()
		{
			for (int i = 0; i < layers.Count; i++)
			{
				if (layers[i] != null)
				{
					layers[i].Mirror(false);
				}
			}
		}

		// The decoration slices go into TMP's arrays first, so the rest pose the cache takes already holds them
		private void SnapshotLayout(TMP_TextInfo textInfo)
		{
			decorations.Build(tmpText, textInfo);
			SnapshotDecoratedLayout(textInfo);
		}

		private void SnapshotDecoratedLayout(TMP_TextInfo textInfo)
		{
			cacheOutOfDate = false;
			meshCache.decorationFirstVertex = decorations.FirstVertex;
			meshCache.decorationVertexCount = decorations.VertexCount;

			if (NeedsBackQuads())
			{
				backQuads.Build(textInfo, decorations.FirstVertex + decorations.VertexCount);
			}
			else
			{
				backQuads.Clear();
			}
			meshCache.backFirstVertex = backQuads.FirstVertex;
			meshCache.backVertexCount = backQuads.VertexCount;

			meshCache.Rebuild(tmpText);

			LayoutVersion++;
		}

		// The per quad data rides with the mesh: uv1 in TMP's arrays, which TMP uploads itself; uv2, uv3, the normals and the tangents set on the mesh,
		// which TMP only rewrites when it resizes it. The normals and tangents (the rect's axes, the em size) only change with a relayout, so
		// includeAxes is false for the write-backs between relayouts. False when there is nothing to send (no writer, or a cache taken before TMP resized)
		private bool UploadQuadData(TMP_TextInfo textInfo, bool includeAxes)
		{
			if (!quadDataWritten || textInfo == null || textInfo.meshInfo == null || textInfo.meshInfo.Length == 0) { return false; }
			if (meshCache.subMeshes.Length == 0) { return false; }

			Mesh mesh = tmpText.mesh;
			ref MeshCache.SubMeshBuffers buffers = ref meshCache.subMeshes[0];
			TMP_MeshInfo meshInfo = textInfo.meshInfo[0];
			int count = buffers.uvChannel2 != null ? buffers.uvChannel2.Length : -1;
			if (mesh == null || mesh.vertexCount != count || meshInfo.uvs2 == null || meshInfo.uvs2.Length != count) { return false; }

			System.Array.Copy(buffers.uvs2, meshInfo.uvs2, count);
			if (includeAxes)
			{
				System.Array.Copy(buffers.normals, meshInfo.normals, count);
				System.Array.Copy(buffers.tangents, meshInfo.tangents, count);
				mesh.SetNormals(buffers.normals);
				mesh.SetTangents(buffers.tangents);
			}
			mesh.SetUVs(2, buffers.uvChannel2);
			mesh.SetUVs(3, buffers.uvChannel3);

			return true;
		}

		// Any layer drawing Extrude needs the copies, and every layer draws the main text's mesh
		public bool NeedsBackQuads()
		{
			bool res = TextBackQuads.IsNeeded(tmpText.fontSharedMaterial);

			for (int i = 0; !res && i < layers.Count; i++)
			{
				res = layers[i] != null && TextBackQuads.IsNeeded(layers[i].LayerMaterial);
			}

			return res;
		}

		// Extrude was turned on or off since the last layout, so the copies have to be added or dropped
		public bool BackQuadsOutOfDate()
		{
			return NeedsBackQuads() != backQuads.Requested;
		}

		// From the bottom and left edges, so rotation and shear keep it and a letter squashed flat on either axis has none
		private static float GetQuadArea(Vector3[] verts, int bottomLeft)
		{
			Vector3 right = verts[bottomLeft + 3] - verts[bottomLeft];
			Vector3 up = verts[bottomLeft + 1] - verts[bottomLeft];
			return Mathf.Abs(right.x * up.y - right.y * up.x);
		}

		// Slices belong to no effect group, so each one takes its owner letter's visibility (alpha ratio times size ratio against the rest pose,
		// size as the square root of the area ratio): the line appears with its letters on reveal and leaves with them on hide, without moving
		private void ApplyDecorationVisibility()
		{
			if (decorations.SliceCount == 0 || meshCache.subMeshes.Length == 0) { return; }

			ref MeshCache.SubMeshBuffers subMesh = ref meshCache.subMeshes[0];
			if (subMesh.currentVerts == null) { return; }
			int numVertices = subMesh.currentVerts.Length;

			for (int s = 0; s < decorations.SliceCount; s++)
			{
				TextDecorationSlice slice = decorations.slices[s];
				if (slice.firstVertex + 3 >= numVertices) { continue; }

				float visibility = 1f;
				int owner = slice.ownerVertex;
				if (owner >= 0 && owner + 3 < numVertices)
				{
					byte srcAlpha = subMesh.srcColors[owner].a;
					float alphaRatio = srcAlpha > 0 ? Mathf.Clamp01((float)subMesh.currentColors[owner].a / srcAlpha) : 1f;

					float srcArea = GetQuadArea(subMesh.srcVerts, owner);
					float sizeRatio = srcArea > 0f ? Mathf.Clamp01(Mathf.Sqrt(GetQuadArea(subMesh.currentVerts, owner) / srcArea)) : 1f;

					visibility = alphaRatio * sizeRatio;
				}

				for (int k = 0; k < 4; k++)
				{
					Color32 color = subMesh.srcColors[slice.firstVertex + k];
					color.a = (byte)Mathf.RoundToInt(color.a * visibility);
					subMesh.currentColors[slice.firstVertex + k] = color;
				}
			}
		}

		// A component destroyed while inactive never detached itself
		private void DropDestroyedStages()
		{
			if (layoutStage is Object destroyedStage && destroyedStage == null) { layoutStage = null; }
			if (outputModifier is Object destroyedModifier && destroyedModifier == null) { outputModifier = null; }
			// A typewriter removed in edit mode gets no OnDisable, so its hook stayed and kept the text off TMP's mesh
			if (reapplyEffects != null && reapplyEffects.Target is Object destroyedTypewriter && destroyedTypewriter == null) { reapplyEffects = null; }
		}

		// Nothing moves, recolours, copies or adds to TMP's quads, so TMP's own arrays are the finished mesh. Call after decorations.Build
		private bool DrawsTMPMeshAsIs()
		{
			if (reapplyEffects != null || layoutStage != null || outputModifier != null) { return false; }
			if (decorations.SliceCount > 0) { return false; }

			for (int i = 0; i < layers.Count; i++)
			{
				if (layers[i] != null) { return false; }
			}

			return !NeedsBackQuads();
		}

		// The quad data into TMP's arrays, which TMP uploads after its relayout callback: uv1 itself, the rest set on the mesh here, as UploadQuadData does
		private void WriteQuadDataAsIs(TMP_TextInfo textInfo)
		{
			quadDataWritten = false;
			if (quadDataWriter == null || textInfo.meshInfo == null || textInfo.meshInfo.Length == 0) { return; }

			TMP_MeshInfo meshInfo = textInfo.meshInfo[0];
			if (meshInfo.vertices == null) { return; }

			int count = meshInfo.vertices.Length;
			if (asIsUvChannel2.Length != count)
			{
				asIsUvChannel2 = new Vector4[count];
				asIsUvChannel3 = new Vector4[count];
			}

			QuadDataTarget target = new QuadDataTarget
			{
				vertices = meshInfo.vertices,
				uvs2 = meshInfo.uvs2,
				uvChannel2 = asIsUvChannel2,
				uvChannel3 = asIsUvChannel3,
				normals = meshInfo.normals,
				tangents = meshInfo.tangents,
				colors = meshInfo.colors32,
			};
			quadDataWritten = quadDataWriter.WriteQuadData(target, textInfo);

			Mesh mesh = tmpText.mesh;
			if (!quadDataWritten || mesh == null || mesh.vertexCount != count) { return; }

			mesh.SetNormals(meshInfo.normals);
			mesh.SetTangents(meshInfo.tangents);
			mesh.SetUVs(2, asIsUvChannel2);
			mesh.SetUVs(3, asIsUvChannel3);
		}

		// A text drawn as TMP made it has no snapshot; TMP's arrays hold its finished mesh, so whatever reads the cache gets one taken from them
		private void EnsureCache()
		{
			if (!cacheOutOfDate || tmpText == null || tmpText.textInfo == null) { return; }

			SnapshotLayout(tmpText.textInfo);
		}

		// The layout stage and the output modifier on top of the effects. Every mesh handed to TMP passes through here, so the version counts every change
		private void FinishOutput()
		{
			DropDestroyedStages();

			ApplyDecorationVisibility();
			meshCache.ApplyLayoutStage(layoutStage);
			if (outputModifier != null)
			{
				outputModifier.ModifyOutput(meshCache);
			}

			// Last, so the copies take the letters exactly as every stage above left them
			if (meshCache.subMeshes.Length > 0)
			{
				backQuads.Mirror(meshCache.subMeshes[0].outputVerts, meshCache.subMeshes[0].outputColors);
			}

			// From the finished positions, so the shader's quad sizes, axes and centers match what is drawn
			quadDataWritten = false;
			if (quadDataWriter != null && meshCache.subMeshes.Length > 0)
			{
				ref MeshCache.SubMeshBuffers buffers = ref meshCache.subMeshes[0];
				QuadDataTarget target = new QuadDataTarget
				{
					vertices = buffers.outputVerts,
					uvs2 = buffers.uvs2,
					uvChannel2 = buffers.uvChannel2,
					uvChannel3 = buffers.uvChannel3,
					normals = buffers.normals,
					tangents = buffers.tangents,
					colors = buffers.outputColors,
					backFirstVertex = meshCache.backFirstVertex,
					backVertexCount = meshCache.backVertexCount,
				};
				quadDataWritten = quadDataWriter.WriteQuadData(target, tmpText.textInfo);
			}

			OutputVersion++;
		}

		// True when TMP's relayout callback took the snapshot, so TMP already uploaded the finished mesh; false when it still waits for WriteChanges
		public bool RebuildCache()
		{
			snapshotTakenByTMP = false;
			UpdateTMPMesh();

			// When the TMP callback ran during the forced update it already snapshotted and finished the mesh, and TMP's arrays hold it
			if (!snapshotTakenByTMP)
			{
				SnapshotLayout(tmpText.textInfo);
				FinishOutput();
				uvUploadPending = true;
				MirrorToLayers();
			}

			return snapshotTakenByTMP;
		}

		// Runs inside TMP's generation (OnPreRenderText): layout is final, mesh not uploaded yet
		public void OnTMPLayoutRegenerated(TMP_TextInfo textInfo)
		{
			if (tmpText == null || textInfo != tmpText.textInfo) { return; }

			snapshotTakenByTMP = true;
			DropDestroyedStages();
			decorations.Build(tmpText, textInfo);

			if (DrawsTMPMeshAsIs())
			{
				cacheOutOfDate = true;
				// Extrude was turned off, so BackQuadsOutOfDate stops asking for a refresh
				backQuads.Clear();
				WriteQuadDataAsIs(textInfo);
				LayoutVersion++;
				OutputVersion++;
				return;
			}

			SnapshotDecoratedLayout(textInfo);

			if (reapplyEffects != null)
			{
				reapplyEffects();
			}

			FinishOutput();
			meshCache.CopyOutputTo(textInfo);
			UploadQuadData(textInfo, true);
			MirrorToLayers();
		}

		// The groups are read off TMP's character list, so a text assigned this frame is laid out first
		private TMP_TextInfo GetCurrentTextInfo()
		{
			if (tmpText.havePropertiesChanged)
			{
				tmpText.ForceMeshUpdate(true, true);
			}
			return tmpText.textInfo;
		}

		public EffectFlag BuildVertexGroupsReveal(GroupType groupType, List<TextParsedGroup> parsedGroups)
		{
			TMP_TextInfo textInfo = GetCurrentTextInfo();
			EnsureCache();
			EffectFlag effectsEnabled = meshCache.BuildVertexReveal(textInfo, groupType, parsedGroups);
			return effectsEnabled;
		}

		public EffectFlag BuildVertexGroupsLooped(GroupType groupType, List<TextParsedGroup> parsedGroups)
		{
			TMP_TextInfo textInfo = GetCurrentTextInfo();
			EnsureCache();
			EffectFlag effectsEnabled = meshCache.BuildVertexGroupsLooped(textInfo, groupType, parsedGroups);
			return effectsEnabled;
		}

		public EffectFlag BuildVertexGroupsHide(GroupType groupType, List<TextParsedGroup> parsedGroups)
		{
			TMP_TextInfo textInfo = GetCurrentTextInfo();
			EnsureCache();
			EffectFlag effectsEnabled = meshCache.BuildVertexHide(textInfo, groupType, parsedGroups);
			return effectsEnabled;
		}

		public MeshCache GetMeshCache()
		{
			EnsureCache();
			return meshCache;
		}

		// The cache as it is, for a reader that only needs it while the text is not drawn as TMP made it (Extrude's draw order), so a plain text never pays for a snapshot
		public MeshCache PeekMeshCache()
		{
			return meshCache;
		}

		public void SetText(string text)
		{
			this.tmpText.text = text;
		}

		public string GetText()
		{
			return tmpText.text;
		}

		public TMP_FontAsset GetFontAsset()
		{
			return tmpText.font;
		}
		 
		public float GetFontSize()
		{
			return tmpText.fontSize;
		}

		public bool HasExtraPadding()
		{
			return tmpText.extraPadding;
		}

		public int GetNumCharacters()
		{
			// Null on a text a script just added, until it sets one
			return tmpText.text != null ? tmpText.text.Length : 0;
		}

		public Bounds GetTextBounds()
		{
			return tmpText.textBounds;
		}
	}
}