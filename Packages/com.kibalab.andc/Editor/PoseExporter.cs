using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using Object = UnityEngine.Object;

namespace K13A.ANDC.Editor
{
    public static class PoseExporter
    {
        public static void Export(GameObject rig, AnimationClip[] clips, int fps, string path)
        {
            if (!rig || clips == null || clips.Length == 0 || fps < 1 || fps > 240)
                throw new ArgumentException("Select a humanoid rig, clips and a sample rate between 1 and 240.");
            foreach (var clip in clips)
                if (!clip || !clip.humanMotion || clip.length <= 0)
                    throw new ArgumentException("Use non-empty Humanoid clips only.");

            var scene = EditorSceneManager.NewPreviewScene();
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var parent = new GameObject("ANDC Preview");
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(parent, scene);
                var instance = Object.Instantiate(rig, parent.transform);
                instance.SetActive(true);
                var animator = instance.GetComponent<Animator>();
                if (!animator || !animator.isHuman || !animator.avatar.isValid)
                    throw new ArgumentException("The rig root needs a valid Humanoid Animator.");
                animator.runtimeAnimatorController = null;
                animator.applyRootMotion = false;
                animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                animator.enabled = true;
                animator.Rebind();
                var ids = new List<byte>();
                var joints = new List<Transform>();
                for (int i = 1; i < (int)HumanBodyBones.LastBone; i++)
                {
                    Transform bone = animator.GetBoneTransform((HumanBodyBones)i);
                    if (!bone) continue;
                    ids.Add((byte)i);
                    joints.Add(bone);
                }
                if (joints.Count == 0) throw new ArgumentException("Expose the rig's bone transforms before export.");
                using (var writer = new BinaryWriter(File.Create(temp)))
                {
                    writer.Write(Encoding.ASCII.GetBytes("ANDP"));
                    writer.Write(ids.Count);
                    writer.Write(ids.ToArray());
                    foreach (var clip in clips) Sample(animator, clip, fps, joints, writer);
                }
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(scene);
                if (File.Exists(temp)) File.Delete(temp);
            }
        }

        private static void Sample(Animator animator, AnimationClip clip, int fps,
            List<Transform> joints, BinaryWriter writer)
        {
            var graph = PlayableGraph.Create("ANDC Sample");
            try
            {
                graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                var output = AnimationPlayableOutput.Create(graph, "Motion", animator);
                var motion = AnimationClipPlayable.Create(graph, clip);
                motion.SetApplyFootIK(false);
                output.SetSourcePlayable(motion);
                graph.Play();
                int count = Mathf.CeilToInt(clip.length * fps);
                for (int frame = 0; frame < count; frame++)
                {
                    motion.SetTime((double)frame / fps);
                    graph.Evaluate(0f);
                    foreach (var joint in joints)
                    {
                        Quaternion q = joint.localRotation;
                        writer.Write(q.x);
                        writer.Write(q.y);
                        writer.Write(q.z);
                        writer.Write(q.w);
                    }
                }
            }
            finally
            {
                graph.Destroy();
            }
        }
    }
}
