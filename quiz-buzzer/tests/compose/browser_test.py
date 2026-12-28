"""Runs a game in a real browser: a host, a player's buzzer and someone watching the scores.

check.sh runs this in a container beside the services. Set SCREENSHOTS to a folder to save pictures of the pages.
"""

import os
import re

from playwright.sync_api import expect, sync_playwright

WEB = "https://web-app:5001"
EMULATOR = "https://emulator:5001"
PASSWORD = os.environ["HOST_PASSWORD"]


def screenshot(page, name):
    folder = os.environ.get("SCREENSHOTS")
    if folder:
        page.screenshot(path=f"{folder}/{name}.png", full_page=True)


def open_page(browser, url, **options):
    # The browser does not know our certificate authority. check.sh checks the web app's certificate separately.
    page = browser.new_context(ignore_https_errors=True, **options).new_page()
    pages.append(page)
    page.set_default_timeout(10_000)
    # Any script error, or anything the security headers block, fails the test.
    page.on("console", lambda message: errors.append(message.text) if message.type == "error" else None)
    page.on("pageerror", lambda error: errors.append(str(error)))
    page.goto(url)
    return page


def sign_in(page, password):
    page.get_by_label("Username").fill("host")
    page.get_by_label("Password").fill(password)
    page.get_by_role("button", name="Sign in").click()


def add_web_player(host, name):
    """Adds a player on the host page, and returns the link that opens their buzzer."""
    host.get_by_label("Player name").fill(name)
    host.get_by_role("button", name="Add web player").click()
    panel = host.get_by_role("region", name=f"Link for {name}")
    expect(panel.get_by_role("img", name="QR code")).to_be_visible()
    return panel.get_by_role("link").get_attribute("href")


def add_physical_buzzer(host, buzzer, name):
    # The section closes when the page is drawn for another game, but stays open otherwise.
    if not host.get_by_label("Buzzer ID").is_visible():
        host.get_by_text("Add a physical buzzer").click()
    host.get_by_label("Buzzer ID").fill(buzzer)
    host.get_by_label("Name", exact=True).fill(name)
    host.get_by_role("button", name="Add physical buzzer").click()


def play(browser):
    # Host pages need a login.
    host = open_page(browser, f"{WEB}/host")
    expect(host).to_have_url(re.compile("/login"))
    # The default, which check.sh has replaced.
    sign_in(host, "quiz-buzzer-demo")
    expect(host.get_by_role("alert")).to_have_text("The username or password is wrong.")
    screenshot(host, "login")
    sign_in(host, PASSWORD)
    expect(host).to_have_url(f"{WEB}/host")

    # Scripts in the page must not be able to read the login.
    assert host.evaluate("document.cookie") == ""

    # Opened before there is a game, to check that the list updates by itself.
    home = open_page(browser, WEB)
    expect(home.get_by_text("No game is being played right now.")).to_be_visible()

    host.get_by_role("button", name="New game").click()
    host.wait_for_url("**/host/games/*")
    game_id = host.url.rsplit("/", 1)[1]

    # Each web player gets a link to a buzzer of their own. Ann has a phone-sized window.
    ann_link = add_web_player(host, "Ann")
    screenshot(host, "host-link")
    bob_link = add_web_player(host, "Bob")
    assert ann_link.startswith(f"{EMULATOR}/play/") and ann_link != bob_link
    expect(home.get_by_role("link", name="Ann, Bob")).to_be_visible()
    ann = open_page(browser, ann_link, viewport={"width": 390, "height": 800})
    bob = open_page(browser, bob_link)
    expect(ann.get_by_text("Waiting for the next question.")).to_be_visible()
    ann_id = ann.get_by_role("heading").inner_text()
    # The host can find a link again later, also after opening the page anew.
    host.reload()
    host.get_by_role("button", name="Show link for Ann").click()
    expect(host.get_by_role("region", name="Link for Ann").get_by_role("link")).to_have_attribute("href", ann_link)
    host.get_by_role("button", name="Hide").click()
    stranger = open_page(browser, f"{EMULATOR}/play/guess")
    expect(stranger.get_by_text("This link does not work any more.")).to_be_visible()

    # A virtual player needs no link. It would press by itself, so it leaves before the first question.
    host.get_by_label("Player name").fill("Robo")
    host.get_by_role("button", name="Add virtual player").click()
    expect(host.get_by_role("row", name="Robo")).to_contain_text("virtual")
    expect(host.get_by_role("button", name="Show link for Robo")).to_have_count(0)
    host.get_by_role("button", name="Remove Robo").click()

    # The host sees when nothing is connected with an ID.
    expect(host.get_by_text("offline")).to_have_count(0)
    add_physical_buzzer(host, "pico-99", "Dan")
    expect(host.get_by_role("row", name="Dan")).to_contain_text("offline")
    screenshot(host, "host-offline")
    host.get_by_role("button", name="Remove Dan").click()
    expect(host.get_by_text("offline")).to_have_count(0)
    add_physical_buzzer(host, ann_id, "Cat")
    expect(host.get_by_role("alert")).to_have_text("That buzzer is already in a game.")

    # Watching needs no login. A phone-sized window.
    viewer = open_page(browser, f"{WEB}/games/{game_id}", viewport={"width": 390, "height": 800})
    expect(viewer.get_by_text("Waiting for the first question")).to_be_visible()
    expect(ann.get_by_role("button", name="Buzz")).to_be_disabled()

    # Ann buzzes first and is wrong. Then Bob is right.
    host.get_by_role("button", name="Open buzzers").click()
    expect(viewer.get_by_text("Buzzers are open")).to_be_visible()
    screenshot(host, "host-open")
    ann.get_by_role("button", name="Buzz").click()
    expect(ann.get_by_role("img", name="Light on")).to_be_visible()
    expect(bob.get_by_role("button", name="Buzz")).to_be_disabled()
    expect(viewer.get_by_text("Ann buzzed first!")).to_be_visible()
    expect(host.get_by_text("Ann buzzed first!")).to_be_visible()
    screenshot(host, "host-won")
    screenshot(viewer, "viewer-won")
    screenshot(ann, "buzzer-won")
    host.get_by_role("button", name="Wrong").click()
    expect(ann.get_by_text("Closed for you this round.")).to_be_visible()
    # Ann's name is crossed out, but not her score.
    crossed_out = re.compile("line-through")
    expect(viewer.get_by_text("Ann", exact=True)).to_have_css("text-decoration", crossed_out)
    expect(viewer.locator(".out")).not_to_have_css("text-decoration", crossed_out)
    bob.get_by_role("button", name="Buzz").click()
    host.get_by_role("button", name="Right").click()
    expect(viewer.get_by_role("listitem").first).to_have_text(re.compile(r"Bob\s*1"))
    screenshot(viewer, "viewer-score")

    host.get_by_role("button", name="End game").click()
    host.get_by_role("button", name="Yes, end it").click()
    expect(viewer.get_by_text("Final scores")).to_be_visible()
    expect(home.get_by_text("No game is being played right now.")).to_be_visible()
    expect(ann.get_by_text("You are not in a game right now.")).to_be_visible()

    # The scores can still be opened afterwards, but an unknown game cannot.
    viewer.reload()
    expect(viewer.get_by_text("Final scores")).to_be_visible()
    viewer.goto(f"{WEB}/games/unknown")
    expect(viewer.get_by_text("This game does not exist")).to_be_visible()

    # Signing out protects the host pages again.
    host.get_by_role("button", name="Sign out").click()
    host.goto(f"{WEB}/host")
    expect(host).to_have_url(re.compile("/login"))


errors = []
pages = []
with sync_playwright() as playwright:
    try:
        play(playwright.chromium.launch())
        assert not errors
    except Exception:
        print("Browser errors:", errors)
        for number, page in enumerate(pages):
            print(f"Page {number}, {page.url}:", page.locator("body").inner_text())
            screenshot(page, f"failed-{number}")
        raise
print("OK")
