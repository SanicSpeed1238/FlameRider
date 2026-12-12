using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;

namespace AllIn1Assets.AllIn1TextShader
{
	public abstract class TextMaterialConfigurator : MonoBehaviour
	{


		private static readonly int PROP_ID_BLENDING_MODE = Shader.PropertyToID("_BlendingMode");

		protected static readonly int PROP_ID_BLURRED_ATLAS = Shader.PropertyToID("_BlurredAtlas");
		protected static readonly int PROP_ID_FONT_ATLAS = Shader.PropertyToID("_MainTex");


		private const string STR_BLENDING_MODE_MULTIPLY = "_BLENDINGMODE_MULTIPLY";
		private const string STR_BLENDING_MODE_ADDITIVE = "_BLENDINGMODE_ADDITIVE";

		// The LOD of AllIn1Text.shader's plain SubShader, below the effect SubShaders' 100
		private const int PLAIN_SUBSHADER_LOD = 50;

		public Material lastMaterial;
		public bool needsRefreshFontReferences; //When true, it's necessary to refresh the blurred atlas reference (and maybe other fields)
		public virtual Material TextMaterial => textComponent != null ? textComponent.fontSharedMaterial : null;
		public TMP_Text textComponent;

		public TextMeshHandler textMeshHandler;

		public TextLayeredComponent textLayeredComponent;


		public abstract void InitMeshHandler();

		protected virtual void SetTextMaterial(Material material)
		{
			textComponent.fontSharedMaterial = material;
		}


		// The effect SubShaders need shader model 3.5 (integer and bit operations on the mesh's quad data): GLES 3.0 and WebGL 2 have it, GLES 2 and WebGL 1 don't
		public static bool AreEffectsSupported()
		{
			return SystemInfo.graphicsShaderLevel >= 35;
		}

		[Obsolete("Effects no longer use compute buffers. Use AreEffectsSupported.")]
		public static bool AreBuffersSupported()
		{
			return AreEffectsSupported();
		}

		[Obsolete("Texts no longer need a material of their own, so there is nothing to claim.")]
		public void ClaimMaterial()
		{
		}

		// #pragma target 3.5 already skips the effect SubShaders below it; this also covers a project that forces a lower level
		protected void UsePlainSubShader()
		{
			if (TextMaterial != null)
			{
				TextMaterial.shader.maximumLOD = PLAIN_SUBSHADER_LOD;
			}
		}

		public void WriteMeshChanges()
		{
			textMeshHandler.WriteChanges(); 
		}

		private void SetBlendSrc(float value)
		{
			TextMaterial.SetFloat("_BlendSrc", value);
		}

		private void SetBlendDst(float value)
		{
			TextMaterial.SetFloat("_BlendDst", value);
		}

		public void SetBlendingAdditive()
		{
			SetBlendSrc((float)BlendMode.One);
			SetBlendDst((float)BlendMode.One);

			TextMaterial.SetFloat(PROP_ID_BLENDING_MODE, 2f);
			TextMaterial.DisableKeyword(STR_BLENDING_MODE_MULTIPLY);
			TextMaterial.EnableKeyword(STR_BLENDING_MODE_ADDITIVE);
		}

		public void SetBlendingMultiply()
		{
			SetBlendSrc((float)BlendMode.DstColor);
			SetBlendDst((float)BlendMode.Zero);

			TextMaterial.SetFloat(PROP_ID_BLENDING_MODE, 1f);
			TextMaterial.DisableKeyword(STR_BLENDING_MODE_ADDITIVE);
			TextMaterial.EnableKeyword(STR_BLENDING_MODE_MULTIPLY);
		}

		// The shader writes premultiplied colour, so plain blending is a new material's One, OneMinusSrcAlpha, with no keyword left from Additive or Multiply
		public void SetBlendingNoBlend()
		{
			SetBlendSrc((float)BlendMode.One);
			SetBlendDst((float)BlendMode.OneMinusSrcAlpha);

			TextMaterial.SetFloat(PROP_ID_BLENDING_MODE, 0f);
			TextMaterial.DisableKeyword(STR_BLENDING_MODE_MULTIPLY);
			TextMaterial.DisableKeyword(STR_BLENDING_MODE_ADDITIVE);
		}

		public virtual void SetFontAtlas(Texture mainAtlasTex)
		{
			TextMaterial.SetTexture(PROP_ID_FONT_ATLAS, mainAtlasTex);
		}

		public virtual void SetBlurredAtlas(Texture blurredAtlasTex)
		{
			TextMaterial.SetTexture(PROP_ID_BLURRED_ATLAS, blurredAtlasTex);
		}

	}
}
