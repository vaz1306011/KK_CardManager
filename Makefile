# 打包成自帶執行環境的單一 exe，參數和 .github/workflows/release.yml 一致

OUT ?= publish

PUBLISH_FLAGS = -c Release -r win-x64 \
	--self-contained true \
	-p:PublishSingleFile=true \
	-p:IncludeNativeLibrariesForSelfExtract=true \
	-p:EnableCompressionInSingleFile=true \
	-p:DebugType=none

.PHONY: publish

publish:
	dotnet publish src/KK_CardManager/KK_CardManager.csproj $(PUBLISH_FLAGS) -o $(OUT)
