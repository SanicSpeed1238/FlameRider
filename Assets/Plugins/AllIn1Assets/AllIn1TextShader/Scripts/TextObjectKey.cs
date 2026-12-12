namespace AllIn1Assets.AllIn1TextShader
{
	//A key per live object for the toolkit's registries and caches, never turned back into the object. GetInstanceID is a compile error from Unity 6.6 on
	public static class TextObjectKey
	{
		public static int Of(UnityEngine.Object obj)
		{
#if UNITY_6000_3_OR_NEWER
			return obj.GetEntityId().GetHashCode();
#else
			return obj.GetInstanceID();
#endif
		}
	}
}
