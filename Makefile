# 打包成自帶執行環境的單一 exe，參數和 .github/workflows/release.yml 一致

OUT ?= publish

PUBLISH_FLAGS = -c Release -r win-x64 \
	--self-contained true \
	-p:PublishSingleFile=true \
	-p:IncludeNativeLibrariesForSelfExtract=true \
	-p:EnableCompressionInSingleFile=true \
	-p:DebugType=none

.PHONY: publish

# --tl:off：預設的終端機輸出只顯示相對路徑，關掉才會印出輸出資料夾的完整路徑
publish:
	dotnet publish src/KK_CardManager/KK_CardManager.csproj $(PUBLISH_FLAGS) -o $(OUT) --tl:off
