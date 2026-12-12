using UnityEngine;
using TMPro;
using UnityEngine.TextCore;

#if UNITY_EDITOR
using UnityEditor.SceneManagement;
#endif

namespace AllIn1Assets.AllIn1TextShader
{
	// Writes what the text shader needs per letter into the text's own mesh (TextQuadData), so the material holds only the look:
	// texts that share a material batch like TMP's, and a still or moving text costs nothing per frame
	[ExecuteInEditMode]
	public class TextMaterialConfiguratorMaster : TextMaterialConfigurator, IQuadDataWriter
	{
		private static readonly int PROP_ID_SCALE_X					= Shader.PropertyToID("_ScaleX");
		private static readonly int PROP_ID_SCALE_Y					= Shader.PropertyToID("_ScaleY");
		private static readonly int PROP_ID_TEXTURE_WIDTH			= Shader.PropertyToID("_TextureWidth");
		private static readonly int PROP_ID_TEXTURE_HEIGHT			= Shader.PropertyToID("_TextureHeight");
		private static readonly int PROP_ID_ATLAS_PADDING			= Shader.PropertyToID("_AtlasPadding");

		private const string DEFAULT_TEXT = "ALLIN1 TEXT";

		// The quad data a canvas has to hand to the shader: TMP itself asks for uv1, the normal and the tangent
		private const AdditionalCanvasShaderChannels QUAD_DATA_CHANNELS = AdditionalCanvasShaderChannels.TexCoord1 | AdditionalCanvasShaderChannels.TexCoord2 |
			AdditionalCanvasShaderChannels.TexCoord3 | AdditionalCanvasShaderChannels.Normal | AdditionalCanvasShaderChannels.Tangent;

		private float[] timingSeeds = new float[0];
		private byte[] ownedVertices = new byte[0];
		// The quads of the last write, gathered before TextQuadData.WriteQuads packs them
		private QuadInput[] quadInputs = new QuadInput[0];

		private bool pendingQuadDataRefresh;

		// The rect the quad data was written for: a text that reads its parent's rect is not relaid out when that rect changes
		private Rect writtenRect;
		private Vector2 writtenRectSize;

		private readonly TextQuadDrawOrder drawOrder = new TextQuadDrawOrder();

		public bool debugEnabled;


		// TMP relays a text out when it enables, and that relayout writes the quad data; outside Play a reload can leave a mesh without it
		private void OnEnable()
		{
			SubscribeToTMPRegeneration();
			if (textMeshHandler != null)
			{
				textMeshHandler.quadDataWriter = this;
			}
			if (!Application.isPlaying)
			{
				pendingQuadDataRefresh = true;
			}
			UpdatePerFrameRegistration();
		}

		private void OnTransformParentChanged()
		{
			EnsureCanvasChannels();
		}

		private void OnCanvasHierarchyChanged()
		{
			EnsureCanvasChannels();
		}

		private void SubscribeToTMPRegeneration()
		{
			if (textComponent == null) { return; }

			textComponent.OnPreRenderText -= OnTMPPreRenderText;
			textComponent.OnPreRenderText += OnTMPPreRenderText;
		}

		private void OnDisable()
		{
			if (textComponent != null)
			{
				textComponent.OnPreRenderText -= OnTMPPreRenderText;
			}

			// The text may go back to a TMP material, whose face texture mapping TMP writes into uv1 again on its next layout
			StopWritingQuadData();
			TextToolkitUpdater.Unregister(this);
		}

		private void OnDestroy()
		{
			StopWritingQuadData();
			TextToolkitUpdater.Unregister(this);
		}

		private void StopWritingQuadData()
		{
			if (textMeshHandler != null && ReferenceEquals(textMeshHandler.quadDataWriter, this))
			{
				textMeshHandler.quadDataWriter = null;
			}
		}

		// TMP relaid the text out (spacing, size, alignment, its rect, a new material or font): the handler snapshots it, writes the quad data
		// into the finished mesh and TMP uploads it. Never relays out from here, so a swap is only taken over, not refreshed
		private void OnTMPPreRenderText(TMP_TextInfo textInfo)
		{
			if (textMeshHandler == null) { return; }

			TakeOverMaterialChange();
			textMeshHandler.OnTMPLayoutRegenerated(textInfo);
			RefreshTimingSeedsInLayers();
			drawOrder.Refresh(textMeshHandler.tmpText, TextMaterial, textMeshHandler.PeekMeshCache(), true);
			UpdatePerFrameRegistration();
		}

		private void Awake()
		{
			if (Application.isPlaying)
			{
				Init();
			}
		}

		// In Play a text is only updated each frame while it needs a look TMP's relayouts can't give: a pending refresh, layers,
		// Extrude (its angle can be animated, and the quads re-sort), or a rect it reads from its parent. Outside Play the editor updates every text
		private void UpdatePerFrameRegistration()
		{
			if (!Application.isPlaying) { return; }

			if (isActiveAndEnabled && NeedsPerFrameUpdate())
			{
				TextToolkitUpdater.Register(this);
			}
			else
			{
				TextToolkitUpdater.Unregister(this);
			}
		}

		private bool NeedsPerFrameUpdate()
		{
			if (pendingQuadDataRefresh || textLayeredComponent != null) { return true; }
			if (textMeshHandler == null || textMeshHandler.tmpText == null) { return false; }

			Rect rect = textMeshHandler.tmpText.rectTransform.rect;
			bool res = rect.width <= 0f || rect.height <= 0f || textMeshHandler.NeedsBackQuads();
			return res;
		}

#if UNITY_EDITOR
		private void Reset()
		{
			this.textComponent = GetComponent<TMP_Text>();
			this.textLayeredComponent = GetComponent<TextLayeredComponent>();

			Init();

			// Only when the component is added in the editor: Init also runs on every Awake and editor refresh, where an empty text is one a script fills later
			if (textMeshHandler != null && textMeshHandler.GetNumCharacters() == 0)
			{
				textMeshHandler.SetText(DEFAULT_TEXT);
			}

			// The object's own scene, not the active one: preview scene objects (the material inspector preview) must not dirty the user's scene
			if (!EditorSceneManager.IsPreviewScene(gameObject.scene))
			{
				EditorSceneManager.MarkSceneDirty(gameObject.scene);
			}
		}
#endif

		public void SetPendingQuadDataRefresh(bool value)
		{
			this.pendingQuadDataRefresh = value;
			UpdatePerFrameRegistration();
		}

		public override void InitMeshHandler()
		{
			int instanceID = TextObjectKey.Of(gameObject);
			textMeshHandler = TextMeshHandlerRegistry.GetOrCreateTextMeshHandler(instanceID, textComponent);
			textMeshHandler.quadDataWriter = this;

			// Layers register first so the write below reaches them too
			if(textLayeredComponent != null)
			{
				textLayeredComponent.InitMeshHandlers();
			}

			// Attaches the spline and warp if they enabled before this handler existed; anything not live stays detached and attaches itself on enable
			AllIn1TextSpline spline = GetComponent<AllIn1TextSpline>();
			bool splineLive = spline != null && spline.enabled && spline.gameObject.activeInHierarchy;
			textMeshHandler.layoutStage = splineLive ? spline : null;

			AllIn1TextWarp warp = GetComponent<AllIn1TextWarp>();
			bool warpLive = warp != null && warp.enabled && warp.gameObject.activeInHierarchy;
			textMeshHandler.outputModifier = warpLive ? warp : null;

			if (splineLive || warpLive)
			{
				textMeshHandler.WriteChanges();
			}
		}

		public void Init()
		{
			// Awake can run inside AddComponent in play mode, before whoever added the component assigns the text
			if (textComponent == null)
			{
				textComponent = GetComponent<TMP_Text>();
			}
			if (textComponent == null) { return; }

			InitMeshHandler();
			SubscribeToTMPRegeneration();

			if (!AreEffectsSupported())
			{
				UsePlainSubShader();
			}

			EnsureCanvasChannels();

			// TMP marks every text it wakes for a layout before it draws, and that layout's callback writes the quad data, so a new text
			// is not relaid out here. Only one already laid out (the component added to a drawn text) or with layers is, once, on its first
			// update. Outside Play the editor always refreshes
			bool layoutComing = Application.isPlaying && textComponent.havePropertiesChanged && textLayeredComponent == null;
			if (layoutComing)
			{
				ApplyChangesToMaterial(TextMaterial);
			}
			else
			{
				SetPendingQuadDataRefresh(true);
			}
		}

		// Relays the text out now, which writes and uploads its quad data through TMP's callback
		public void RefreshQuadData()
		{
			if (textMeshHandler == null || textMeshHandler.tmpText == null) { return; }

			EnsureCanvasChannels();
			ApplyChangesToMaterial(TextMaterial);
			if (textLayeredComponent != null)
			{
				textLayeredComponent.UpdateMaterials();
			}

			// TMP's relayout callback writes and uploads the data; a snapshot taken without it still has to be sent
			if (!textMeshHandler.RebuildCache())
			{
				textMeshHandler.WriteChanges();
			}
			pendingQuadDataRefresh = false;
		}

		[System.Obsolete("The per letter data moved from compute buffers to the mesh. Use RefreshQuadData.")]
		public void RefreshBuffers()
		{
			RefreshQuadData();
		}

		[System.Obsolete("The per letter data moved from compute buffers to the mesh. Use RefreshQuadData.")]
		public void RefreshBuffersData(bool updateTimingSeed)
		{
			RefreshQuadData();
		}

		[System.Obsolete("The per letter data moved from compute buffers to the mesh. Use RefreshQuadData.")]
		public void UpdateMaterial()
		{
			RefreshQuadData();
		}

		[System.Obsolete("Use SetPendingQuadDataRefresh.")]
		public void SetPendingBufferRefreshing(bool value)
		{
			SetPendingQuadDataRefresh(value);
		}

		[System.Obsolete("There are no compute buffers to release any more.")]
		public void ReleaseBuffers()
		{
		}

		// Nothing here runs per letter: a relayout already wrote the quad data. Only a swap TMP did not relay out for, a rect it did not see change,
		// and Extrude toggled or turned are caught. In Play only texts that need it are called (UpdatePerFrameRegistration)
		public void UpdateConfiguration(bool forceRefresh = false)
		{
			if (textMeshHandler == null || textMeshHandler.tmpText == null || !IsValidText() || TextMaterial == null)
			{
				// Nothing drawn yet: the relayout that gives the text its letters writes their quad data
				pendingQuadDataRefresh = false;
				UpdatePerFrameRegistration();
				return;
			}

			forceRefresh |= TakeOverMaterialChange();

			if (textLayeredComponent != null)
			{
				textLayeredComponent.RefreshLayerGraphics();
			}

			if (forceRefresh || pendingQuadDataRefresh || textMeshHandler.BackQuadsOutOfDate() || RectChangedUnseen())
			{
				RefreshQuadData();
			}

			// Catches Extrude being toggled or turned on a still text
			drawOrder.Refresh(textMeshHandler.tmpText, TextMaterial, textMeshHandler.PeekMeshCache(), false);

			UpdatePerFrameRegistration();
		}

		// True when the text was given another material since the last look: only a font change carries the previous look over, since the text
		// was given its new font's material. A material picked on purpose (a preset, a swap from code) keeps its own values, and a saved one is never written
		private bool TakeOverMaterialChange()
		{
			Material mat = TextMaterial;
			if (mat == null) { return false; }

			if (lastMaterial == null)
			{
				lastMaterial = mat;
			}

			//TODO: Fix the string comparison
			if (lastMaterial == mat || mat.shader.name != "AllIn1Text/AllIn1Text") { return false; }

			if (WasMadeForAnotherFont(lastMaterial) && !IsSavedMaterial(mat))
			{
				CopyMatchingPropertiesKeepingLightAngle(mat, lastMaterial);
			}
			lastMaterial = mat;
			CheckAtlasFontReference();
			RefreshFontAtlas();
			ApplyChangesToMaterial(mat);
			needsRefreshFontReferences = true;
			return true;
		}

		// TMP relays a text out when its own rect changes, but not when the parent rect it falls back to does, nor (every Unity version) on a pivot change alone
		private bool RectChangedUnseen()
		{
			Rect rect = textMeshHandler.tmpText.rectTransform.rect;
			bool res = rect != writtenRect || ((rect.width <= 0f || rect.height <= 0f) && GetRectSize() != writtenRectSize);
			return res;
		}

		// rect.size, not sizeDelta: with stretched anchors sizeDelta is only the offset from the parent. A text with no size of its own reads its parent's
		private Vector2 GetRectSize()
		{
			Vector2 res = textMeshHandler.tmpText.rectTransform.rect.size;
			if (res.x <= 0f || res.y <= 0f)
			{
				RectTransform parentRectTransform = textMeshHandler.tmpText.rectTransform.parent as RectTransform;
				if (parentRectTransform != null)
				{
					res = parentRectTransform.rect.size;
				}
			}

			return res;
		}

		// The quad data rides on uv2, uv3, the normal and the tangent, which a canvas only hands to the shader when asked
		private void EnsureCanvasChannels()
		{
			if (!(textComponent is TextMeshProUGUI)) { return; }

			Canvas canvas = textComponent.canvas;
			if (canvas == null) { return; }

			AddCanvasChannels(canvas);
			AddCanvasChannels(canvas.rootCanvas);
		}

		private static void AddCanvasChannels(Canvas canvas)
		{
			if ((canvas.additionalShaderChannels & QUAD_DATA_CHANNELS) != QUAD_DATA_CHANNELS)
			{
				canvas.additionalShaderChannels |= QUAD_DATA_CHANNELS;
			}
		}

		private bool IsValidText()
		{
			bool res = textMeshHandler.GetNumCharacters() > 0;
			return res;
		}

		// TMP's own glyph scale: a 3D text that is not orthographic is laid out at a tenth of its font size
		private float GetEmSize()
		{
			TMP_Text tmpText = textMeshHandler.tmpText;
			float res = tmpText.fontSize * textMeshHandler.GetFontAsset().faceInfo.scale * (tmpText.isOrthographic ? 1f : 0.1f);
			return res;
		}

		private void EnsureSeedCapacity(int vertexCount)
		{
			if (timingSeeds.Length != vertexCount)
			{
				// Seeds carried over, so growing the text does not restart time based effects on the letters already there; a 0 is a slot no glyph has used
				System.Array.Resize(ref timingSeeds, vertexCount);
			}
			if (ownedVertices.Length != vertexCount)
			{
				ownedVertices = new byte[vertexCount];
			}
		}

		// The text shader reads this data; TMP's own shaders read uv1 as face texture mapping and the normals for lighting, so a text given
		// one of theirs is left as TMP made it. The shader is cached, since its name is a new string on every read
		private bool UsesTextShader()
		{
			Material mat = TextMaterial;
			if (mat == null) { return false; }

			Shader shader = mat.shader;
			if (shader != checkedShader)
			{
				checkedShader = shader;
				checkedShaderIsText = shader != null && shader.name.StartsWith("AllIn1Text/");
			}
			return checkedShaderIsText;
		}

		private Shader checkedShader;
		private bool checkedShaderIsText;

		// IQuadDataWriter: called by the handler with every finished mesh, so the data always matches the drawn positions
		public bool WriteQuadData(QuadDataTarget target, TMP_TextInfo textInfo)
		{
			if (textInfo == null || textInfo.characterInfo == null || !UsesTextShader() || !target.Fits()) { return false; }

			// Placed positions, so the shader's quad sizes, axes and centers match what TMP renders
			Vector3[] vertices = target.vertices;
			TMP_Text tmpText = textMeshHandler.tmpText;

			writtenRect = tmpText.rectTransform.rect;
			writtenRectSize = GetRectSize();
			Vector2 pivot = tmpText.rectTransform.pivot;
			QuadTextValues text = new QuadTextValues
			{
				rectSize = writtenRectSize,
				// The pivot sets where the rect sits in its own local space, so the corner is only -size/2 for a centered pivot
				bottomLeft = new Vector2(-writtenRectSize.x * pivot.x, -writtenRectSize.y * pivot.y),
				emSize = GetEmSize(),
				extraPadding = textMeshHandler.HasExtraPadding() ? 1 : 0,
			};

			EnsureSeedCapacity(vertices.Length);
			int quadCount = GatherQuads(target, textInfo);
			WriteGatheredQuads(target, quadCount, ref text);
			return true;
		}

		// TMP's own character list, which only managed code can read: rich text tags never reach it, and vertexIndex says where each visible glyph's quad sits
		private int GatherQuads(QuadDataTarget target, TMP_TextInfo textInfo)
		{
			int vertexCount = target.vertices.Length;
			TextDecorationBuilder decorations = textMeshHandler.decorations;
			// A glyph and its back copy each, plus every decoration slice and its copy
			int capacity = (textInfo.characterCount + decorations.SliceCount) * 2;
			if (quadInputs.Length < capacity)
			{
				quadInputs = new QuadInput[capacity];
			}

			int count = 0;
			int numCharacters = textInfo.characterCount;
			for (int i = 0; i < numCharacters; i++)
			{
				ref TMP_CharacterInfo characterInfo = ref textInfo.characterInfo[i];
				if (!characterInfo.isVisible) { continue; }
				// Sprites and glyphs from other font assets (fallbacks, bold typefaces) render through TMP sub meshes with their own material
				if (characterInfo.materialReferenceIndex != 0) { continue; }
				if (characterInfo.textElement == null) { continue; }

				int bottomLeftIndex = characterInfo.vertexIndex;
				if (bottomLeftIndex + 3 >= vertexCount) { continue; }

				GlyphRect glyphRect = characterInfo.textElement.glyph.glyphRect;

				// A seed of 0 marks a slot no glyph has used yet
				float timingSeed = timingSeeds[bottomLeftIndex] == 0f ? Random.Range(0f, 100f) : timingSeeds[bottomLeftIndex];

				AddQuad(ref count, bottomLeftIndex, glyphRect, TextQuadData.KIND_GLYPH, timingSeed);
				AddBackQuad(ref count, target, bottomLeftIndex, glyphRect, TextQuadData.KIND_GLYPH, timingSeed);
			}

			GatherDecorationQuads(ref count, target);
			return count;
		}

		// Slices sample the '_' glyph: lines its middle column along the whole cell, marks one point inside it, so neighbouring slices meet without a seam
		private void GatherDecorationQuads(ref int count, QuadDataTarget target)
		{
			TextDecorationBuilder decorations = textMeshHandler.decorations;
			if (!decorations.HasUnderscore || decorations.SliceCount == 0) { return; }

			GlyphRect rect = decorations.UnderscoreRect;
			int vertexCount = target.vertices.Length;

			for (int r = 0; r < decorations.RunCount; r++)
			{
				TextDecorationRun run = decorations.runs[r];

				// One seed for the whole run, kept while its first slice stays where it is, so time based effects move the line as one piece
				int runFirstVertex = decorations.slices[run.firstSlice].firstVertex;
				bool hasSeed = runFirstVertex < timingSeeds.Length && timingSeeds[runFirstVertex] != 0f;
				float runSeed = hasSeed ? timingSeeds[runFirstVertex] : Random.Range(0f, 100f);

				for (int s = run.firstSlice; s < run.firstSlice + run.sliceCount; s++)
				{
					TextDecorationSlice slice = decorations.slices[s];
					if (slice.firstVertex + 3 >= vertexCount) { continue; }

					int kind = slice.kind == TextDecorationKind.HIGHLIGHT ? TextQuadData.KIND_MARK : TextQuadData.KIND_LINE;
					AddQuad(ref count, slice.firstVertex, rect, kind, runSeed);
					AddBackQuad(ref count, target, slice.firstVertex, rect, kind, runSeed);
				}
			}
		}

		// The back copy reads the same glyph with the same seed, so time based effects move both as one
		private void AddBackQuad(ref int count, QuadDataTarget target, int sourceIndex, GlyphRect glyphRect, int kind, float timingSeed)
		{
			if (target.backVertexCount == 0 || sourceIndex >= target.backVertexCount) { return; }

			int backIndex = target.backFirstVertex + sourceIndex;
			if (backIndex + 3 >= target.vertices.Length) { return; }

			AddQuad(ref count, backIndex, glyphRect, kind + TextQuadData.KIND_BACK_OFFSET, timingSeed);
		}

		private void AddQuad(ref int count, int bottomLeftIndex, GlyphRect glyphRect, int kind, float timingSeed)
		{
			if (count == quadInputs.Length)
			{
				System.Array.Resize(ref quadInputs, count * 2 + 8);
			}

			quadInputs[count++] = new QuadInput
			{
				bottomLeftIndex = bottomLeftIndex,
				kind = kind,
				timingSeed = timingSeed,
				glyphX = glyphRect.x,
				glyphY = glyphRect.y,
				glyphWidth = glyphRect.width,
				glyphHeight = glyphRect.height,
			};
		}

		// Every index was checked while gathering and every array against the vertex count (QuadDataTarget.Fits, EnsureSeedCapacity)
		private unsafe void WriteGatheredQuads(QuadDataTarget target, int quadCount, ref QuadTextValues text)
		{
			int vertexCount = target.vertices.Length;

			fixed (QuadInput* quads = quadInputs)
			fixed (Vector3* vertices = target.vertices)
			fixed (Vector2* uvs2 = target.uvs2)
			fixed (Vector4* uvChannel2 = target.uvChannel2)
			fixed (Vector4* uvChannel3 = target.uvChannel3)
			fixed (Vector3* normals = target.normals)
			fixed (Vector4* tangents = target.tangents)
			fixed (Color32* colors = target.colors)
			fixed (float* seeds = timingSeeds)
			fixed (byte* owned = ownedVertices)
			{
				TextQuadData.WriteQuads(quads, quadCount, ref text, vertexCount, vertices, uvs2, uvChannel2, uvChannel3, normals, tangents, colors, seeds, owned);
			}
		}

		private void RefreshTimingSeedsInLayers()
		{
			if (textLayeredComponent != null)
			{
				textLayeredComponent.RefreshTimingSeedsInLayers(false);
			}
		}

		// The look's font values (atlas size and padding) the shader reads; a saved material is only written outside Play, so its file never changes in Play
		public void ApplyChangesToMaterial(Material mat)
		{
			if (mat == null || textMeshHandler == null) { return; }
#if UNITY_EDITOR
			if (Application.isPlaying && UnityEditor.EditorUtility.IsPersistent(mat)) { return; }
#endif
			TMP_FontAsset font = textMeshHandler.GetFontAsset();
			SetFloatIfDifferent(mat, PROP_ID_TEXTURE_WIDTH, font.atlasWidth);
			SetFloatIfDifferent(mat, PROP_ID_TEXTURE_HEIGHT, font.atlasHeight);
			SetFloatIfDifferent(mat, PROP_ID_ATLAS_PADDING, font.atlasPadding);
			SetFloatIfDifferent(mat, PROP_ID_SCALE_X, 1f);
			SetFloatIfDifferent(mat, PROP_ID_SCALE_Y, 1f);
		}

		private static void SetFloatIfDifferent(Material mat, int propertyID, float value)
		{
			if (mat.HasProperty(propertyID) && mat.GetFloat(propertyID) != value)
			{
				mat.SetFloat(propertyID, value);
			}
		}

		// The previous material was set up for another font's atlas, so the text's font changed since
		private bool WasMadeForAnotherFont(Material previous)
		{
			Texture previousAtlas = previous.HasProperty(PROP_ID_FONT_ATLAS) ? previous.GetTexture(PROP_ID_FONT_ATLAS) : null;
			bool res = previousAtlas != null && previousAtlas != textMeshHandler.GetFontAsset().atlasTexture;
			return res;
		}

		private static bool IsSavedMaterial(Material mat)
		{
#if UNITY_EDITOR
			return UnityEditor.AssetDatabase.Contains(mat);
#else
			return false;
#endif
		}

		public bool IsFontAtlasSet()
		{
			Texture fontAtlasTex = TextMaterial.GetTexture(PROP_ID_FONT_ATLAS);
			bool res = fontAtlasTex != null;
			return res;
		}

		public void RefreshFontAtlas()
		{
			TMP_FontAsset font = textMeshHandler.GetFontAsset();
			SetFontAtlas(font.atlasTexture);
		}

		public TMP_FontAsset GetFontAsset()
		{
			return textMeshHandler.GetFontAsset();
		}

		public override void SetFontAtlas(Texture mainAtlasTex)
		{
			base.SetFontAtlas(mainAtlasTex);

			if(textLayeredComponent != null)
			{
				textLayeredComponent.SetFontAtlas(mainAtlasTex);
			}
		}

		public override void SetBlurredAtlas(Texture blurredAtlasTex)
		{
			base.SetBlurredAtlas(blurredAtlasTex);

			if (textLayeredComponent != null)
			{
				textLayeredComponent.SetBlurredAtlas(blurredAtlasTex);
			}
		}

		public void Dispose()
		{
			StopWritingQuadData();
		}

		public void CheckAtlasFontReference()
		{
			bool fontAtlasSet = IsFontAtlasSet();

			if (!fontAtlasSet)
			{
				TMP_FontAsset font = textMeshHandler.GetFontAsset();
				SetFontAtlas(font.atlasTexture);
			}
		}

		public void InitMaterial(Material mat)
		{
			mat.SetFloat("_BlendSrc", 1);
			mat.SetFloat("_BlendDst", 10);
			mat.SetFloat("_ZTestMode", 4);
			mat.SetFloat("_CullingMode", 0);
			mat.SetFloat("_ZWrite", 0);
			mat.SetFloat("_ColorMask", 15);

			CheckAtlasFontReference();
		}

		private static readonly int PROP_ID_LIGHT_ANGLE = Shader.PropertyToID("_LightAngle");

		// TMP's SDF shaders name their light angle the same but in radians (ours is in degrees), so a value coming from a TMP material is not taken
		public static bool IsTMPLightAngle(Material source, Material target)
		{
			return source != null && target != null && source.shader != null && source.shader.name.StartsWith("TextMeshPro/")
				&& source.HasProperty(PROP_ID_LIGHT_ANGLE) && target.HasProperty(PROP_ID_LIGHT_ANGLE);
		}

		public static void CopyMatchingPropertiesKeepingLightAngle(Material target, Material source)
		{
			bool keepLightAngle = IsTMPLightAngle(source, target);
			float lightAngle = keepLightAngle ? target.GetFloat(PROP_ID_LIGHT_ANGLE) : 0f;

			target.CopyMatchingPropertiesFromMaterial(source);

			if (keepLightAngle) { target.SetFloat(PROP_ID_LIGHT_ANGLE, lightAngle); }
		}

		public string GetBlurredAtlasName(string originalAtlasName)
		{
			string res = $"{originalAtlasName}_Blurred";
			return res;
		}
	}
}
