#include <ctranslate2/translator.h>
#include <sentencepiece_processor.h>
#include <iostream>
#include <string>

int main(int argc, char** argv) try {
    if (argc != 2) return 1;
    const std::string direction(argv[1]);
    if (direction != "en-zh" && direction != "zh-en") return 1;
    sentencepiece::SentencePieceProcessor tokenizer;
    if (!tokenizer.Load(direction + "/source.spm").ok()) return 2;
    ctranslate2::Translator translator(direction, ctranslate2::Device::CPU,
                                      ctranslate2::ComputeType::INT8);
    ctranslate2::TranslationOptions options;
    options.beam_size = 1;
    options.max_decoding_length = 384;
    std::string line;
    while (std::getline(std::cin, line)) {
        std::vector<std::string> tokens;
        if (!tokenizer.Encode(line, &tokens).ok()) return 3;
        if (!tokens.empty()) {
            if (tokens.size() > 256) return 4;
            if (direction == "en-zh") tokens.insert(tokens.begin(), ">>cmn_Hans<<");
            tokens.emplace_back("</s>");
            const auto result = translator.translate_batch({tokens}, options);
            const auto& output = result.at(0).output();
            if (output.empty() || output.size() >= options.max_decoding_length) return 5;
            std::string text;
            if (!tokenizer.Decode(output, &text).ok() || text.empty()) return 5;
            std::cout << text;
        }
        std::cout << std::endl;
    }
    return 0;
} catch (...) {
    return 6;
}
