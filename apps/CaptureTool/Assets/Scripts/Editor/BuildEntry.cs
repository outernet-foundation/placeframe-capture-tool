using System;
using UnityEditor;
using UnityEngine;

namespace Placeframe.Client
{
    public static class BuildEntry
    {
        public static void Run()
        {
            try
            {
                Outernet.PlayerBuild.Run();
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                EditorApplication.Exit(1);
            }
        }
    }
}
