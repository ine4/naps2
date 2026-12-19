# ScannerApp component notices

ScannerApp is a modified distribution of NAPS2. See the installed LICENSE and THIRD_PARTY files for the NAPS2 license, component credits and license texts. Release source and build scripts are available from https://github.com/ine4/naps2/releases.

The offline runtime includes these additional components.

* PaddlePaddle [PP-LCNet document orientation](https://huggingface.co/PaddlePaddle/PP-LCNet_x1_0_doc_ori_onnx) and [UVDoc unwarping](https://huggingface.co/PaddlePaddle/UVDoc_onnx) ONNX model exports, Apache License 2.0.
* Tesseract contributors' English recognition models from [tessdata_fast](https://github.com/tesseract-ocr/tessdata_fast) and [tessdata_best](https://github.com/tesseract-ocr/tessdata_best), Apache License 2.0. See section [2] in THIRD_PARTY for the license text.
* [CPython](https://www.python.org/), [NumPy](https://numpy.org/), [OpenCV](https://opencv.org/), [ONNX Runtime DirectML](https://github.com/microsoft/onnxruntime), [tesserocr](https://github.com/sirfz/tesserocr) and their dependencies. Runtime notices are distributed in SmartScan/runtime, including LICENSE.txt and package metadata directories.
* [Pillow 13.0.0](https://github.com/python-pillow/Pillow/tree/13.0.0) and [pillow-heif 1.9.0](https://github.com/bigcat88/pillow_heif/tree/v1.9.0) include image codecs such as [libheif 1.23.7](https://github.com/strukturag/libheif), [libde265 1.1.3](https://github.com/strukturag/libde265) and [x265](https://bitbucket.org/multicoreware/x265_git/). See the wheel licenses in SmartScan/runtime.
* The scan_pixels native helper uses png, fast_image_resize, serde_json and their dependencies. See licenses/rust for license texts and SmartScan/native/Cargo.lock in the release source for versions.
