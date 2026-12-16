# The NativeAOT binary of the web host on a runtime-deps image: no .NET runtime in it, and no shell.
# docker build -t plumbapp . && docker run --rm -p 8080:8080 plumbapp
FROM mcr.microsoft.com/dotnet/sdk:11.0-aot AS build
WORKDIR /src
# the files restore reads first, so a change to code alone reuses the restored packages
COPY Directory.Build.props Directory.Packages.props ./
COPY PlumbApp.Domain/PlumbApp.Domain.csproj PlumbApp.Domain/
COPY PlumbApp.Services/PlumbApp.Services.csproj PlumbApp.Services/
COPY PlumbApp.Web/PlumbApp.Web.csproj PlumbApp.Web/
RUN dotnet restore PlumbApp.Web/PlumbApp.Web.csproj
COPY PlumbApp.Domain PlumbApp.Domain
COPY PlumbApp.Services PlumbApp.Services
COPY PlumbApp.Web PlumbApp.Web
RUN dotnet publish PlumbApp.Web/PlumbApp.Web.csproj -c Release -p:PublishAot=true --no-restore -o /app

FROM mcr.microsoft.com/dotnet/runtime-deps:11.0-resolute-chiseled
WORKDIR /app
COPY --from=build /app/PlumbApp.Web ./
# runtime-deps sets no port, unlike the aspnet images; 8080 is what they use, and a non-root user may bind it
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
# the image's own non-root user (`app`)
USER $APP_UID
ENTRYPOINT ["./PlumbApp.Web"]
