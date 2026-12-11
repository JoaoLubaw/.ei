# ------------------------------------------------------------------------------
# Builds the Android app (Release: .aab for the Play Store + .apk) of Pontuei.App inside Docker.
#
#   docker build -f Pontuei.App/Build/Android/Dockerfile --target export --output type=local,dest=dist/app \
#     --build-arg MAUI_API_BASE_URL=... --build-arg MAUI_STORAGE_BASE_URL=... \
#     --build-arg MAUI_GOOGLE_WEB_CLIENT_ID=... --build-arg GOOGLE_SERVICES_BASE64=... .
#
# Signing with the upload key (CI): pass the keystore and its passwords as BuildKit secrets.
# They are only mounted while the publish step runs and are never stored in an image layer:
#     --secret id=android_keystore,src=upload.keystore \
#     --secret id=android_store_pass,env=ANDROID_KEYSTORE_PASSWORD \
#     --secret id=android_key_pass,env=ANDROID_KEY_PASSWORD \
#     --build-arg ANDROID_KEY_ALIAS=upload
# Without them (local builds) the app is signed with the debug key.
#
# The "export" stage contains only the .aab and the .apk, so --output writes just those files.
# ------------------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build-env
WORKDIR /src

# USER: the Android SDK installer (InstallAndroidDependencies) fails without it in containers.
ENV ANDROID_SDK_ROOT=/opt/android-sdk \
    JAVA_HOME=/usr/lib/jvm/java-17-openjdk-amd64 \
    USER=root

RUN apt-get update && apt-get install -y --no-install-recommends \
        openjdk-17-jdk-headless \
        unzip \
    && rm -rf /var/lib/apt/lists/*

# MAUI for Android (not just the plain "android" workload)
RUN dotnet workload install maui-android

# Android SDK/platform tools required by the build (downloaded by the .NET Android tooling).
# Only the project files are copied first, so this slow step stays cached across code changes.
COPY Pontuei.App/Pontuei.App.csproj Pontuei.App/Directory.Packages.props Pontuei.App/global.json Pontuei.App/
COPY Pontuei.Shared/Pontuei.Shared.csproj Pontuei.Shared/
RUN dotnet build Pontuei.App/Pontuei.App.csproj -t:InstallAndroidDependencies \
        -p:AndroidSdkDirectory=$ANDROID_SDK_ROOT \
        -p:JavaSdkDirectory=$JAVA_HOME \
        -p:AcceptAndroidSDKLicenses=True

ARG MAUI_API_BASE_URL
ARG MAUI_STORAGE_BASE_URL
ARG MAUI_GOOGLE_WEB_CLIENT_ID
ARG GOOGLE_SERVICES_BASE64
# Build number (Android versionCode): the UTC build time (yyDDDHHMM) in CI; 1 for local builds
ARG APP_BUILD_NUMBER=1
# Alias of the upload key inside the keystore (not a secret)
ARG ANDROID_KEY_ALIAS=upload

COPY . .

# 1. Runtime config read by AppConfig (appsettings.Local.json is gitignored)
RUN printf '{\n  "Api": { "BaseUrl": "%s" },\n  "Storage": { "BaseUrl": "%s" },\n  "Google": { "WebClientId": "%s" }\n}\n' \
        "$MAUI_API_BASE_URL" "$MAUI_STORAGE_BASE_URL" "$MAUI_GOOGLE_WEB_CLIENT_ID" > Pontuei.App/appsettings.Local.json

# 2. Firebase config (google-services.json is gitignored); required by the GoogleServicesJson build item
RUN if [ -z "$GOOGLE_SERVICES_BASE64" ]; then echo "GOOGLE_SERVICES_BASE64 is required" >&2; exit 1; fi \
    && echo "$GOOGLE_SERVICES_BASE64" | base64 -d > Pontuei.App/google-services.json

# 3. Release .aab + .apk (AndroidPackageFormats is set in the .csproj for Release),
#    signed with the upload key when the keystore secret is provided.
RUN --mount=type=secret,id=android_keystore \
    --mount=type=secret,id=android_store_pass \
    --mount=type=secret,id=android_key_pass \
    set -e; \
    SIGNING=""; \
    if [ -s /run/secrets/android_keystore ]; then \
        echo "Signing with the upload key (alias: $ANDROID_KEY_ALIAS)"; \
        ANDROID_STORE_PASS="$(cat /run/secrets/android_store_pass)"; \
        ANDROID_KEY_PASS="$(cat /run/secrets/android_key_pass)"; \
        export ANDROID_STORE_PASS ANDROID_KEY_PASS; \
        SIGNING="-p:AndroidKeyStore=true -p:AndroidSigningKeyStore=/run/secrets/android_keystore -p:AndroidSigningKeyAlias=$ANDROID_KEY_ALIAS -p:AndroidSigningStorePass=env:ANDROID_STORE_PASS -p:AndroidSigningKeyPass=env:ANDROID_KEY_PASS"; \
    else \
        echo "No upload keystore provided: signing with the debug key"; \
    fi; \
    dotnet publish Pontuei.App/Pontuei.App.csproj -c Release \
        -p:ApplicationVersion=$APP_BUILD_NUMBER \
        -p:AndroidSdkDirectory=$ANDROID_SDK_ROOT \
        -p:JavaSdkDirectory=$JAVA_HOME \
        $SIGNING \
        -o /artifacts; \
    ls -la /artifacts

# Only the packages, for `docker build --output`
FROM scratch AS export
COPY --from=build-env /artifacts/com.pontuei.app-Signed.aab /
COPY --from=build-env /artifacts/com.pontuei.app-Signed.apk /

# Used by the local docker-compose "pontuei-app-builder" service (copies /artifacts to ./dist/app)
FROM build-env AS runner
