using xg;

namespace SampleGame
{
    // A pass shader asset (a .hlsl with //@pass fullscreen) loaded for a render feature. Load starts loading it by the
    // GUID in its .xmd; Handle is 0 until it is ready, so a feature's Setup simply adds no pass before then. When the
    // editor rebuilds the shader (an edit, or the project's first build) the resource goes stale and is loaded again.
    public sealed class PassShader
    {
        private readonly string _guid;
        private ResourceHandle _resource;
        private ulong _handle;

        public PassShader(string guid)
        {
            _guid = guid;
        }

        public ulong Handle
        {
            get
            {
                if (_resource.IsValid && Resources.IsStale(_resource))
                {
                    Resources.Release(_resource);
                    _handle = 0;
                    Load();
                }
                if (_handle == 0 && _resource.State == ResourceState.Ready)
                    _handle = Resources.GetShader(_resource);
                return _handle;
            }
        }

        public void Load()
        {
            uint type = Resources.FindType(Resources.ShaderType);
            if (type != 0)
                _resource = Resources.Acquire(type, ResourceID.Parse(_guid));
        }

        public void Release()
        {
            if (_resource.IsValid)
                Resources.Release(_resource);
            _resource = default;
            _handle = 0;
        }
    }
}
