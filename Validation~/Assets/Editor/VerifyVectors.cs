using System;
using System.IO;
using K13A.TNMC;
using UnityEditor;
using UnityEngine;

public static class VerifyVectors
{
    public static void Run()
    {
        var shader = Shader.Find("TNMC/Read Field");
        var lights = AssetDatabase.LoadAssetAtPath<TNMCVectorModel>("Assets/Generated/Lights.tnv");
        var rotations = AssetDatabase.LoadAssetAtPath<TNMCVectorModel>("Assets/Generated/Rotations.tnv");
        if (!lights || !rotations) throw new Exception("Missing trained vector models");
        using (var probe = new NeuralProbe(shader, lights))
        {
            probe.Lights();
            probe.Report();
        }
        using var file = new BinaryReader(File.OpenRead("Results/holdout.tnposes"));
        if (file.ReadUInt32() != 0x31504e54) throw new Exception("Wrong format");
        int n = file.ReadInt32();
        file.ReadBytes(n);
        var source = new Quaternion[n];
        using var pose = new NeuralProbe(shader, rotations);
        while (file.BaseStream.Position < file.BaseStream.Length)
        {
            for (int i = 0; i < n; i++)
                source[i] = new Quaternion(file.ReadSingle(), file.ReadSingle(), file.ReadSingle(), file.ReadSingle());
            pose.Pose(source);
        }
        pose.Report();
    }
}
