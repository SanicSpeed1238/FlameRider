using UnityEngine;

namespace AllIn1Assets.AllIn1TextShader
{
	[ExecuteInEditMode]
	public class TextMaterialConfiguratorSlave : TextMaterialConfigurator
	{
		public TextMaterialConfiguratorMaster master;
		public TextLayerGraphic layerGraphic;

		public int index;

		public override Material TextMaterial => layerGraphic != null ? layerGraphic.LayerMaterial : null;

		protected override void SetTextMaterial(Material material)
		{
			if (layerGraphic != null)
			{
				layerGraphic.LayerMaterial = material;
			}
		}

		public override void InitMeshHandler()
		{
			if (master == null || layerGraphic == null) { return; }

			int instanceID = TextObjectKey.Of(master.gameObject);
			textMeshHandler = TextMeshHandlerRegistry.GetTextMeshHandler(instanceID);
			if (textMeshHandler != null)
			{
				textMeshHandler.SetLayer(index, layerGraphic);
			}
		}

		public void Init(TextLayeredComponent textLayeredComponent, TextMaterialConfiguratorMaster master, int index)
		{
			if (layerGraphic == null)
			{
				layerGraphic = GetComponent<TextLayerGraphic>();
			}

			this.textLayeredComponent = textLayeredComponent;
			this.master = master;
			this.index = index;

			InitMeshHandler();
		}

		public void UpdateMaterial()
		{
			Material mat = TextMaterial;
			if (mat == null || master == null) { return; }

			master.ApplyChangesToMaterial(mat);
		}

		public void RefreshLayerGraphic()
		{
			if (layerGraphic != null)
			{
				layerGraphic.RefreshLayer();
			}
		}

		public override void SetFontAtlas(Texture mainAtlasTex)
		{
			if (TextMaterial == null) { return; }

			base.SetFontAtlas(mainAtlasTex);

			// The canvas takes the atlas from the graphic, which reads it off the material only when the material is dirty
			layerGraphic.SetMaterialDirty();
		}

		public override void SetBlurredAtlas(Texture blurredAtlasTex)
		{
			if (TextMaterial == null) { return; }

			base.SetBlurredAtlas(blurredAtlasTex);
		}

		// The layer draws the main text's quad data, seeds included, unless it has a timing seed of its own; reroll gives it new ones
		public void RefreshTimingSeeds(bool reroll)
		{
			if (layerGraphic == null) { return; }

			layerGraphic.SetCustomTimingSeeds(IsCustomTimingSeed(), reroll);
		}

		private bool IsCustomTimingSeed()
		{
			bool res = textLayeredComponent != null && index >= 0 && index < textLayeredComponent.slaveLayers.Count && textLayeredComponent.slaveLayers[index].customTimingSeed;
			return res;
		}
	}
}
