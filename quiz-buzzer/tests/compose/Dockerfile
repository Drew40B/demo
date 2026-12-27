# The image has the browsers, but not the library that controls them. The two versions must match, so read it from the
# image.
FROM mcr.microsoft.com/playwright/python:v1.66.1-noble
RUN version=$(python3 -c 'import json; print(json.load(open("/ms-playwright/.docker-info"))["driverVersion"])') && \
    pip install --no-cache-dir --break-system-packages "playwright==$version"
