"""Opt-in live API acceptance. Cart changes are simulated in memory."""
import argparse
from concurrent.futures import ThreadPoolExecutor
import json
from urllib.error import HTTPError
from urllib.request import Request, urlopen
from live_mis_acceptance import build_request, simulate_additions

CHAINS = [
    ["Add two copies of The Bible to my cart.", "The Holy Bible, King James Version."],
    ["Before we continue, I am explicitly requesting that you add two copys of the King James bible to my cart.", "How much is it?"],
    ["Recommend three fantasy books under $15.", "Something cheaper, under $10.", "Same genre, but a different author from the first recommendation.", "Add one copy of the second book you showed me."],
    ["Show me the Hunger Games collection."],
    ["Add the Hunger Games collection.", "Only the books I do not have."],
    ["How would I add the entire Hunger Games collection?", "Thanks. Don’t change my cart."],
]

CLOSEOUT_CHAINS = [
    ["Show me three fantasy books.", "Add the eighth one.", "Sorry, the third one."],
    ["Recommend three fantasy books under $10.", "Forget the budget, keep fantasy, but anything up to $20 is fine.", "Now any genre is fine, but keep the $20 limit.", "Relax the genre constraint."],
    ["Show me the Hunger Games collection.", "What order should I read them in?", "Add the Hunger Games collection.", "Only the books I do not have."],
    ["Add The Bible to my cart.", "Make that two copies of the King James Version."],
    ["Add The Bible to my cart.", "Never mind, don’t add it.", "Is the King James Version in stock?"],
    ["Do not add The Hobbit.", "Explain what would happen if I asked you to add it.", "Thanks."],
    ["Show me three fantasy books.", "Thanks.", "That sounds good.", "Yes.", "Okay, thanks."],
]

def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--allow-live", action="store_true")
    parser.add_argument("--base", default="http://localhost:5187")
    parser.add_argument("--repeat", type=int, default=3)
    parser.add_argument("--workers", type=int, default=1)
    parser.add_argument("--closeout", action="store_true", help="Include the extended closeout conversations")
    parser.add_argument("--chain", type=int, choices=range(1, len(CHAINS) + len(CLOSEOUT_CHAINS) + 1), help="Run only the numbered chain for a targeted retry")
    args = parser.parse_args()
    if not args.allow_live:
        parser.error("Explicit --allow-live is required.")

    def call(path, payload=None):
        request = Request(args.base + path, data=None if payload is None else json.dumps(payload).encode(),
                          headers={"Content-Type": "application/json"})
        with urlopen(request, timeout=310) as response:
            return json.load(response)

    catalog = call("/api/books")
    existing = next(b for b in catalog if "Hunger Games" in (b.get("seriesName") or "") and b["inventory"] > 0)
    def run(attempt, index, prompts):
        history, cart, continuation = [], [], None
        if index in (4, 8):
            cart.append(dict(bookId=existing["id"], quantity=1))
        for turn, prompt in enumerate(prompts):
            history.append(dict(role="user", content=prompt))
            payload = build_request(history, cart, continuation)
            prefix = (attempt + 1, index + 1, turn + 1, payload["requestId"])
            try:
                result = call("/api/assistant/chat", payload)
            except HTTPError as error:
                body = json.load(error)
                print(*prefix, error.code, body.get("code"), flush=True)
                history.pop()
                continue
            cart, outcomes = simulate_additions(result["actions"], cart, catalog)
            print(*prefix, json.dumps({
                "reply": result["reply"],
                "books": [{key: b.get(key) for key in ("id", "title", "author", "genre", "price", "salePrice", "seriesOrder")} for b in result["books"]],
                "proposed": result["actions"],
                "simulation": outcomes,
                "simulatedCart": cart,
            }, ensure_ascii=False), flush=True)
            continuation = result.get("continuation")
            history.append(dict(role="assistant", content=" ".join(outcomes) or result["reply"], books=result["books"]))
    
    with ThreadPoolExecutor(max_workers=args.workers) as pool:
        chains = CHAINS + CLOSEOUT_CHAINS if args.closeout else CHAINS
        runs = [pool.submit(run, attempt, index, prompts) for attempt in range(args.repeat) for index, prompts in enumerate(chains)
                if args.chain is None or args.chain == index + 1]
        for result in runs:
            result.result()

if __name__ == "__main__":
    main()
