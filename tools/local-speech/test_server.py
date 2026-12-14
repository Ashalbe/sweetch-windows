"""Small output-format tests; does not load a model or access a microphone."""
import unittest
import server


class SubtitleTests(unittest.TestCase):
    def test_timestamp_carries_milliseconds(self):
        self.assertEqual(server.timestamp(59.9997), "00:01:00,000")
        self.assertEqual(server.timestamp(3600.001, "."), "01:00:00.001")

    def test_subtitles_preserve_russian_and_timestamps(self):
        segments = [{"start": 1.2, "end": 3.456, "text": " Проверка русской речи. "}]
        self.assertEqual(server.subtitles(segments), "1\n00:00:01,200 --> 00:00:03,456\nПроверка русской речи.\n\n")
        self.assertEqual(server.subtitles(segments, True), "WEBVTT\n\n1\n00:00:01.200 --> 00:00:03.456\nПроверка русской речи.\n\n")

    def test_empty_audio_has_no_fake_subtitle_text(self):
        self.assertEqual(server.subtitles([]).strip(), "")
        self.assertEqual(server.subtitles([], True).strip(), "WEBVTT")


if __name__ == "__main__":
    unittest.main()
