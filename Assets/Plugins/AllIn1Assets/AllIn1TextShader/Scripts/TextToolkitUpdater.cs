using System.Collections.Generic;
using UnityEngine;

namespace AllIn1Assets.AllIn1TextShader
{
	// In Play, the only per frame work: the few texts that still need a look each frame (a pending refresh, layers, Extrude, a parent's rect).
	// A text TMP relays out on every change of its own needs nothing per frame, so it is not even called
	public static class TextToolkitUpdater
	{
		private static readonly List<TextMaterialConfiguratorMaster> configurators = new List<TextMaterialConfiguratorMaster>();
		private static readonly HashSet<TextMaterialConfiguratorMaster> registered = new HashSet<TextMaterialConfiguratorMaster>();
		private static Runner runner;

		// Domain reload may be off, so the lists from a previous play session are dropped here
		[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
		private static void ResetSession()
		{
			configurators.Clear();
			registered.Clear();
			runner = null;
		}

		public static void Register(TextMaterialConfiguratorMaster configurator)
		{
			if (!Application.isPlaying || !registered.Add(configurator)) { return; }

			configurators.Add(configurator);
			EnsureRunner();
		}

		public static void Unregister(TextMaterialConfiguratorMaster configurator)
		{
			if (registered.Remove(configurator))
			{
				configurators.Remove(configurator);
			}
		}

		private static void EnsureRunner()
		{
			if (runner != null) { return; }

			// Hidden, but not DontSave: that would keep it alive past Play, one more left behind every session
			GameObject go = new GameObject("AllIn1Text Updater");
			go.hideFlags = HideFlags.HideInHierarchy | HideFlags.NotEditable;
			Object.DontDestroyOnLoad(go);
			runner = go.AddComponent<Runner>();
		}

		// Backwards, since a text that no longer needs it leaves the list during its own update
		private static void LateUpdateAll()
		{
			for (int i = configurators.Count - 1; i >= 0; i--)
			{
				if (i >= configurators.Count) { continue; }

				TextMaterialConfiguratorMaster configurator = configurators[i];
				if (configurator == null)
				{
					registered.Remove(configurator);
					configurators.RemoveAt(i);
					continue;
				}

				configurator.UpdateConfiguration();
			}
		}

		private class Runner : MonoBehaviour
		{
			private void LateUpdate()
			{
				LateUpdateAll();
			}
		}
	}
}
