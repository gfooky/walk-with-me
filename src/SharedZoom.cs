using Odaclick.TWD.Agents.Players;
using Odaclick.TWD.InGameSequences;
using Unity.Cinemachine;
using UnityEngine;

namespace WalkWithMe
{
    /// <summary>
    /// Opens the shared camera up when the players separate, just enough to keep both on screen.
    /// It sits on the game's own virtual cameras and widens the final lens each frame, so the
    /// camera's settings, rails and position are never modified. Widening the lens (instead of
    /// pulling the camera back) keeps it from ending up behind walls and props.
    /// </summary>
    internal class SharedZoom : CinemachineExtension
    {
        // How much of the half-screen the players may use before the view starts to open.
        private const float HorizontalMargin = 0.8f;
        private const float VerticalMargin = 0.9f;
        private const float CharacterHeight = 1.9f;
        // Below NearDistance the game's framing is left alone; the zoom is fully active at FarDistance.
        private const float NearDistance = 3f;
        private const float FarDistance = 6f;
        private const float OpenTime = 0.3f;
        private const float CloseTime = 0.9f;

        // The live zoom, so a camera that has just been picked starts from the current one.
        private static float _current = 1f;

        private float _zoom = 1f;
        private float _velocity;

        /// <summary>Makes sure the camera the game is using has the zoom.</summary>
        internal static void Attach(CinemachineCamera camera)
        {
            if (camera == null || camera.GetComponent<SharedZoom>() != null) return;
            camera.gameObject.AddComponent<SharedZoom>()._zoom = _current;
        }

        /// <summary>The camera on screen, for when the level hasn't picked one through its rooms yet.</summary>
        internal static CinemachineCamera ActiveCamera()
        {
            var main = Camera.main;
            var brain = main != null ? main.GetComponent<CinemachineBrain>() : null;
            return brain != null ? brain.ActiveVirtualCamera as CinemachineCamera : null;
        }

        protected override void PostPipelineStageCallback(CinemachineVirtualCameraBase vcam, CinemachineCore.Stage stage, ref CameraState state, float deltaTime)
        {
            if (stage != CinemachineCore.Stage.Finalize || vcam != ComponentOwner) return;

            float target = TargetZoom(ref state);
            if (deltaTime < 0f)
            {
                _zoom = target; // camera cut
                _velocity = 0f;
            }
            else if (deltaTime > 0f)
            {
                _zoom = Mathf.SmoothDamp(_zoom, target, ref _velocity, target > _zoom ? OpenTime : CloseTime, Mathf.Infinity, deltaTime);
            }
            if (CinemachineCore.IsLive(vcam)) _current = _zoom;
            if (_zoom <= 1.001f) return;

            if (state.Lens.Orthographic)
                state.Lens.OrthographicSize *= _zoom;
            else
                state.Lens.FieldOfView = 2f * Mathf.Rad2Deg * Mathf.Atan(HalfHeight(ref state) * _zoom);
        }

        private static float HalfHeight(ref CameraState state) => Mathf.Tan(state.Lens.FieldOfView * 0.5f * Mathf.Deg2Rad);

        // Levels whose scenery ends right above (and below) the game's framing: opening up more than
        // this shows the void as a black strip.
        private static float SceneLimit(string scene) => scene == "Level_2B" ? 1.3f : float.MaxValue;

        private static float TargetZoom(ref CameraState state)
        {
            float max = Mathf.Max(1f, Mathf.Min(Plugin.CameraMaxZoom.Value, SceneLimit(UnityEngine.SceneManagement.SceneManager.GetActiveScene().name)));
            var p1 = CoopManager.P1;
            var p2 = CoopState.P2;
            if (max <= 1f || p1 == null || p2 == null || InGameSequence.IGS_PLAYING) return 1f;
            if (Downed.AnyDowned) return 1f; // the camera follows whoever is standing

            float apart = Mathf.InverseLerp(NearDistance, FarDistance, Vector3.Distance(p1.transform.position, p2.transform.position));
            if (apart <= 0f) return 1f;

            float needed = Mathf.Clamp(Mathf.Max(ZoomFor(p1, ref state), ZoomFor(p2, ref state)), 1f, max);
            return Mathf.Lerp(1f, needed, apart);
        }

        /// <summary>The zoom that fits a whole character inside the margins, from the unzoomed lens.</summary>
        private static float ZoomFor(PlayerController pc, ref CameraState state)
        {
            var feet = pc.transform.position;
            return Mathf.Max(ZoomFor(feet, ref state), ZoomFor(feet + Vector3.up * CharacterHeight, ref state));
        }

        private static float ZoomFor(Vector3 world, ref CameraState state)
        {
            var local = Quaternion.Inverse(state.GetFinalOrientation()) * (world - state.GetFinalPosition());
            float halfHeight;
            if (state.Lens.Orthographic)
            {
                halfHeight = state.Lens.OrthographicSize;
            }
            else
            {
                if (local.z < 0.1f) return float.MaxValue; // behind the camera
                halfHeight = HalfHeight(ref state) * local.z;
            }
            float halfWidth = halfHeight * state.Lens.Aspect;
            return Mathf.Max(Mathf.Abs(local.x) / (halfWidth * HorizontalMargin), Mathf.Abs(local.y) / (halfHeight * VerticalMargin));
        }
    }
}
