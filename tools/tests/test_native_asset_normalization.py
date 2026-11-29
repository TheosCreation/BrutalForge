import importlib.util
from pathlib import Path
import unittest

spec=importlib.util.spec_from_file_location('normalizer',Path(__file__).resolve().parents[1]/'Normalize-NativeAssets.py')
normalizer=importlib.util.module_from_spec(spec)
spec.loader.exec_module(normalizer)


class NativeAssetNormalizationChecks(unittest.TestCase):
    def test_identifiers_preserve_references_content_and_formatting(self):
        original='''<entity id="stable">\r\n  <component type="Unity.AI.Navigation.NavMeshSurface"><field name="note">UnityEngine.Transform</field><field ref="same" /></component>\r\n  <data type='UnityEditor.Animations.AnimatorController'/>\r\n  <component type="UnityEngine.Transform"/>\r\n</entity>'''
        expected=original.replace('type="Unity.AI.Navigation.NavMeshSurface"','type="Imported.NavigationSurface"').replace("type='UnityEditor.Animations.AnimatorController'","type='Imported.Animation.AnimatorController'").replace('type="UnityEngine.Transform"','type="Engine.Transform"')
        result=normalizer.normalize(original)
        self.assertEqual(expected,result)
        self.assertEqual(result,normalizer.normalize(result))

    def test_native_and_game_types_are_not_metadata(self):
        for name in ['Engine.Transform','Engine.AnimationClip','PlayerMovement','OctNavVolume','TMPro.TextMeshProUGUI']:
            self.assertEqual(name,normalizer.native_type(name))
        self.assertEqual('Imported.Audio.AudioMixerController',normalizer.native_type('UnityEditor.Audio.AudioMixerController'))


if __name__=='__main__':
    unittest.main()
