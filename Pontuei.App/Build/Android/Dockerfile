# ------------------------------------------------------------------------------
# Builds the Android APK (Release) of Pontuei.App inside Docker.
#
#   docker build -f Pontuei.App/Build/Android/Dockerfile --target export --output type=local,dest=dist/app \
#     --build-arg MAUI_API_BASE_URL=... --build-arg MAUI_STORAGE_BASE_URL=... \
#     --build-arg MAUI_GOOGLE_WEB_CLIENT_ID=... --build-arg GOOGLE_SERVICES_BASE64=... .
#
# The "export" stage contains only the .apk, so --output writes just that file.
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
# Build number (Android versionCode): the CI run number; 1 for local builds
ARG APP_BUILD_NUMBER=1

COPY . .

# 1. Runtime config read by AppConfig (appsettings.Local.json is gitignored)
RUN printf '{\n  "Api": { "BaseUrl": "%s" },\n  "Storage": { "BaseUrl": "%s" },\n  "Google": { "WebClientId": "%s" }\n}\n' \
        "$MAUI_API_BASE_URL" "$MAUI_STORAGE_BASE_URL" "$MAUI_GOOGLE_WEB_CLIENT_ID" > Pontuei.App/appsettings.Local.json

# 2. Firebase config (google-services.json is gitignored); required by the GoogleServicesJson build item
RUN if [ -z "$GOOGLE_SERVICES_BASE64" ]; then echo "GOOGLE_SERVICES_BASE64 is required" >&2; exit 1; fi \
    && echo "$GOOGLE_SERVICES_BASE64" | base64 -d > Pontuei.App/google-services.json

# 3. Release APK (AndroidPackageFormat=apk is set in the .csproj for Release)
RUN dotnet publish Pontuei.App/Pontuei.App.csproj -c Release \
        -p:ApplicationVersion=$APP_BUILD_NUMBER \
        -p:AndroidSdkDirectory=$ANDROID_SDK_ROOT \
        -p:JavaSdkDirectory=$JAVA_HOME \
        -o /artifacts \
    && ls -la /artifacts

# Only the APK, for `docker build --output`
FROM scratch AS export
COPY --from=build-env /artifacts/com.pontuei.app-Signed.apk /

# Used by the local docker-compose "pontuei-app-builder" service (copies /artifacts to ./dist/app)
FROM build-env AS runner
